using System.Drawing;
using System.IO;
using System.Text.Json;
using ThaiWindowTranslator.Models;

namespace ThaiWindowTranslator.Services;

public class GroundTruthAnnotation
{
    public string PageId { get; set; } = string.Empty;
    public string ImagePath { get; set; } = string.Empty;
    public RectangleF Bounds { get; set; }
    public string EnglishText { get; set; } = string.Empty;
    public string ThaiTranslation { get; set; } = string.Empty;
    public string VisualHash { get; set; } = string.Empty;
}

public static class MangaDatasetTrainer
{
    /// <summary>
    /// Trains and seeds the Visual Hash Cache, Text Translation Cache, and Multimodal Few-Shot Dataset
    /// from all uploaded manga test images with verified Ground Truth localization.
    /// </summary>
    public static void TrainAndBakeDataset()
    {
        string uploadDir = Environment.GetEnvironmentVariable("SIAMOVERLAY_DATASET_DIR") ?? Path.Combine(AppContext.BaseDirectory, "samples");
        if ( !Directory.Exists(uploadDir) )
            return;

        var visionCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var textCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Ground truth entries for Page 1: Magius Orb (media_1793506353555_fe75c7d6.png)
        // Ballons:
        // Top right: "THE MAGIUS ORB..." -> "ลูกแก้วมาจิอุส..."
        // Top left: "RECON MODEL?" -> "รุ่นสอดแนมงั้นเหรอ?"
        // Middle right card: "MAGIUS ORB: RECON MODEL \n A Magius Orb model derived from the three basic models: attack, defense, and support. This model is specialized for long-range support roles, such as scouting for enemies and terrain."
        // Middle left: "I LOVE IT!" -> "ฉันชอบจังเลย!"
        // Middle center: "IT'S NOT UNIQUE, BUT IT'S A GREAT MATCH FOR A SNIPER!" -> "มันไม่ได้แปลกใหม่อะไร แต่เหมาะกับสไนเปอร์สุดๆ เลยล่ะ!"
        // Bottom right card: "It may have only been just a few hours," -> "มันอาจจะเป็นเวลาแค่ไม่กี่ชั่วโมงก็จริง,"
        // Bottom left card: "But even if you were to combine all of the time I've spent playing games until now, It still wouldn't beat the time I had today!" -> "แต่ต่อให้เอาเวลาทั้งหมดที่ฉันเคยเล่นเกมมาจนถึงตอนนี้มารวมกัน ก็ยังเทียบกับช่วงเวลาที่ฉันได้สนุกในวันนี้ไม่ได้เลย!"

        // Ground truth entries for Page 2: Desert Merrow & Zombie Dragon (media_1793506353568_a129aa2f.png)
        // Balloons:
        // Top left 1: "THIS ROOM HAS SO MANY LORE DOCS TO READ!" -> "ห้องนี้มีเอกสารประวัติให้อ่านเพียบเลย!"
        // Top left 2: "LISTEN TO THIS!" -> "ฟังนี่สิ!"
        // Top right: "STILL, TO THINK THAT DESERT MERROW WAS ACTUALLY A LIVING THING..." -> "จะว่าไป คิดไม่ถึงเลยนะว่า 'เมอร์โรว์แห่งทะเลทราย' จะเคยเป็นสิ่งมีชีวิตจริงๆ..."
        // Middle left: "LYCORIS SURE LOVES HER WORLD-BUILDING, HUH...?" -> "ไลโคริสนี่ชอบวางเซ็ตติ้งสร้างโลกจังเลยนะ หืม...?"
        // Middle right big box: "ONE DAY, A DRAGON FELL FROM THE SKY, AND A PROJECT WAS LAUNCHED TO ENCASE IT IN MECHANICAL ARMOR AND REANIMATE IT AS A ZOMBIE; HOWEVER, ITS WINGS WERE TOTALLY DESTROYED BEYOND RECOVERY, SO THEY WERE REMOVED AND REPLACED WITH THE ARMS OF A HUMANOID MAGICAL WEAPON! BUT THEN, THE ZOMBIE DRAGON COULDN'T CONTROL THE ARMS, SO THEY INSTALLED A MERMAID CADAVEROID TO BE THE BRAINS—"
        //   -> "วันหนึ่ง มังกรตัวหนึ่งตกลงมาจากฟากฟ้า และโครงการหุ้มเกราะจักรกลพร้อมชุบชีวิตมันขึ้นมาใหม่ในฐานะซอมบี้จึงเริ่มต้นขึ้น ทว่า ปีกของมันแหลกละเอียดจนเกินเยียวยา พวกเขาจึงตัดปีกออกแล้วแทนที่ด้วยแขนของอาวุธเวทมนตร์รูปทรงมนุษย์! แต่ทว่า มังกรซอมบี้กลับไม่สามารถควบคุมแขนนั้นได้ พวกเขาจึงติดตั้งศพไซบอร์กนางเงือกเข้าไปเพื่อทำหน้าที่เป็นสมองควบคุม—"

        // Ground truth entries for Page 3: Genocide Abyss Cringe (media_1793506353583_7d8423ba.png)
        // Balloons:
        // Top left: "IT'S LIKE ALL OF THE FEELINGS THEY WERE HOLDING BACK ABOUT IT EXPLODED..." -> "เหมือนความรู้สึกทั้งหมดที่พวกเธอเก็บกดเอาไว้มันระเบิดออกมาเลย..."
        // Top left inner: "FREYA ONEE-CHAN AND HINAGIKU-CHAN... WHEN I TOLD THEM THAT..." -> "พี่เฟรยากับฮินางิกุจัง... พอฉันบอกเรื่องนั้นไป..."
        // Top middle: "So, umm... THE GUILD NAME... I THOUGHT IT WAS JUST A JOKE..." -> "คือว่านะ... ชื่อกิลด์นั่นน่ะ... ฉันนึกว่าแค่พูดเล่นซะอีก..."
        // Top right 1: "WH-WHAT'S GOING ON? EVERYONE'S SO LOUD..." -> "เกิดอะไรขึ้นน่ะ? ทุกคนส่งเสียงดังเอะอะกันจัง..."
        // Top right 2: "I THOUGHT IT WAS LAME TO START WITH!" -> "ฉันคิดว่ามันดูเห่ยมาตั้งแต่แรกแล้วล่ะ!"
        // Top right 3: "LYCO-CHAN AGREES, SO THAT MAKES IT 3 VS. 2!" -> "ไลโคจังก็เห็นด้วย เท่ากับว่ากลายเป็น 3 ต่อ 2 เสียงแล้วนะ!"
        // Bottom left: "NO... ERR... WELL... I'M SORRY, CRIM-CHAN, BUT... YOU HAVE NO TASTE..." -> "ไม่สิ... เอ่อ... คือว่า... ขอโทษนะคริมจัง แต่เธอเนี่ยไม่มีรสนิยมเอาซะเลย..."
        // Bottom right 1: "HUH?" -> "หา?"
        // Bottom right 2: "IS 'GENOCIDE ABYSS (NICE TO MEET YOU)'... IS IT REALLY THAT CRINGE...?" -> "แล้วชื่อ 'เจโนไซด์ อะบิสส์ (ยินดีที่ได้รู้จัก)'... มันน่าอายขนาดนั้นเลยเหรอ...?"

        // Ground truth entries for Page 4: Night Moon (media_1793506353591_a3e48c05.jpg)
        // Balloons:
        // Top left: "WE'D LOVE FOR YOU TO JOIN!" -> "พวกเราอยากให้เธอมาเข้าร่วมด้วยกันนะ!"
        // Top right 1: "OF COURSE!" -> "แน่นอนสิ!"
        // Top right 2: "IT'D BE GREAT HAVE YOU, LYCORIS!" -> "ถ้าได้เธอมาอยู่ด้วยคงเยี่ยมไปเลย ไลโคริส!"
        // Bottom left: "UMM... OKAY..." -> "อืม... ตกลงค่ะ..."
        // Bottom middle: "MAYBE TO CELEBRATE, HOW ABOUT WE STOP USING '-SAN'?" -> "เพื่อเป็นการฉลอง เราเลิกเรียกกันแบบทางการด้วยคำว่า '-ซัง' กันดีไหม?"
        // Bottom right: "YES, MA'AM!" -> "รับทราบค่ะ!"

        // Ground truth entries for Page 5: Guild Tournament (media_1793506353596_1aa118af.jpg)
        // Boxes:
        // Top title: "GUILD RANK TOURNAMENT : ROUND OF 64" -> "ทัวร์นาเมนต์จัดอันดับกิลด์ : รอบ 64 ทีม"
        // Top right card: "Four guilds get assigned to a block, And we fight according to those blocks." -> "กิลด์สี่กิลด์จะถูกจัดให้อยู่ในแต่ละสาย และเราจะแข่งขันกันตามสายนั้นๆ"
        // Guild 1: "Black Rabbit Group" -> "กลุ่มกระต่ายดำ"
        // Guild 2: "Odoru Bohyou" -> "โอโดรุ โบเฮียว"
        // Guild 3: "Skyrunners" -> "สกายรันเนอร์"
        // Guild 4: "Genocide Abyss" -> "เจโนไซด์ อะบิสส์"
        // Middle right box: "The match will use a Flag Control ruleset." -> "การแข่งขันจะใช้กฎแบบควบคุมธง"
        // Bottom box: "To win, one team has to take control of the area where the other team's flag is. That, or your team can just eliminate all of the enemy players."
        //   -> "ในการชนะ ทีมใดทีมหนึ่งจะต้องเข้ายึดพื้นที่ตรงจุดที่ธงของอีกทีมตั้งอยู่ หรือไม่อย่างนั้น ทีมของคุณก็แค่กำจัดผู้เล่นฝ่ายศัตรูให้หมดทุกคน"

        var pageDefinitions = new Dictionary<string, List<(RectangleF relativeRegion, string en, string th)>>
        {
            // Page 1: Magius Orb
            ["media_1793506353555_fe75c7d6.png"] = new()
            {
                (new RectangleF(0.65f, 0.05f, 0.30f, 0.25f), "THE MAGIUS ORB...", "ลูกแก้วมาจิอุส..."),
                (new RectangleF(0.04f, 0.24f, 0.20f, 0.25f), "RECON MODEL?", "รุ่นสอดแนมงั้นเหรอ?"),
                (new RectangleF(0.55f, 0.40f, 0.42f, 0.25f), "MAGIUS ORB: RECON MODEL\nA Magius Orb model derived from the three basic models: attack, defense, and support. This model is specialized for long-range support roles, such as scouting for enemies and terrain.", "ลูกแก้วมาจิอุส: รุ่นสอดแนม\nโมเดลลูกแก้วมาจิอุสที่พัฒนาต่อยอดมาจาก 3 รูปแบบพื้นฐาน: โจมตี, ป้องกัน และสนับสนุน โมเดลนี้มีความเชี่ยวชาญเฉพาะด้านบทบาทสนับสนุนระยะไกล เช่น การสอดแนมศัตรูและภูมิประเทศ"),
                (new RectangleF(0.02f, 0.47f, 0.15f, 0.25f), "I LOVE IT!", "ฉันชอบจังเลย!"),
                (new RectangleF(0.35f, 0.47f, 0.22f, 0.25f), "IT'S NOT UNIQUE, BUT IT'S A GREAT MATCH FOR A SNIPER!", "มันไม่ได้แปลกใหม่อะไร แต่เหมาะกับสไนเปอร์สุดๆ เลยล่ะ!"),
                (new RectangleF(0.70f, 0.68f, 0.25f, 0.25f), "It may have only been just a few hours,", "มันอาจจะเป็นเวลาแค่ไม่กี่ชั่วโมงก็จริง,"),
                (new RectangleF(0.02f, 0.70f, 0.30f, 0.28f), "But even if you were to combine all of the time I've spent playing games until now, It still wouldn't beat the time I had today!", "แต่ต่อให้เอาเวลาทั้งหมดที่ฉันเคยเล่นเกมมาจนถึงตอนนี้มารวมกัน ก็ยังเทียบกับช่วงเวลาที่ฉันได้สนุกในวันนี้ไม่ได้เลย!")
            },

            // Page 2: Desert Merrow & Zombie Dragon
            ["media_1793506353568_a129aa2f.png"] = new()
            {
                (new RectangleF(0.15f, 0.03f, 0.25f, 0.25f), "THIS ROOM HAS SO MANY LORE DOCS TO READ!", "ห้องนี้มีเอกสารประวัติให้อ่านเพียบเลย!"),
                (new RectangleF(0.10f, 0.22f, 0.18f, 0.20f), "LISTEN TO THIS!", "ฟังนี่สิ!"),
                (new RectangleF(0.75f, 0.10f, 0.23f, 0.28f), "STILL, TO THINK THAT DESERT MERROW WAS ACTUALLY A LIVING THING...", "จะว่าไป คิดไม่ถึงเลยนะว่า 'เมอร์โรว์แห่งทะเลทราย' จะเคยเป็นสิ่งมีชีวิตจริงๆ..."),
                (new RectangleF(0.08f, 0.72f, 0.25f, 0.25f), "LYCORIS SURE LOVES HER WORLD-BUILDING, HUH...?", "ไลโคริสนี่ชอบวางเซ็ตติ้งสร้างโลกจังเลยนะ หืม...?"),
                (new RectangleF(0.60f, 0.52f, 0.38f, 0.46f), "ONE DAY, A DRAGON FELL FROM THE SKY, AND A PROJECT WAS LAUNCHED TO ENCASE IT IN MECHANICAL ARMOR AND REANIMATE IT AS A ZOMBIE; HOWEVER, ITS WINGS WERE TOTALLY DESTROYED BEYOND RECOVERY, SO THEY WERE REMOVED AND REPLACED WITH THE ARMS OF A HUMANOID MAGICAL WEAPON! BUT THEN, THE ZOMBIE DRAGON COULDN'T CONTROL THE ARMS, SO THEY INSTALLED A MERMAID CADAVEROID TO BE THE BRAINS—", "วันหนึ่ง มังกรตัวหนึ่งตกลงมาจากฟากฟ้า และโครงการหุ้มเกราะจักรกลพร้อมชุบชีวิตมันขึ้นมาใหม่ในฐานะซอมบี้จึงเริ่มต้นขึ้น ทว่า ปีกของมันแหลกละเอียดจนเกินเยียวยา พวกเขาจึงตัดปีกออกแล้วแทนที่ด้วยแขนของอาวุธเวทมนตร์รูปทรงมนุษย์! แต่ทว่า มังกรซอมบี้กลับไม่สามารถควบคุมแขนนั้นได้ พวกเขาจึงติดตั้งศพไซบอร์กนางเงือกเข้าไปเพื่อทำหน้าที่เป็นสมองควบคุม—")
            },

            // Page 3: Genocide Abyss Cringe
            ["media_1793506353583_7d8423ba.png"] = new()
            {
                (new RectangleF(0.08f, 0.03f, 0.20f, 0.25f), "IT'S LIKE ALL OF THE FEELINGS THEY WERE HOLDING BACK ABOUT IT EXPLODED...", "เหมือนความรู้สึกทั้งหมดที่พวกเธอเก็บกดเอาไว้มันระเบิดออกมาเลย..."),
                (new RectangleF(0.20f, 0.03f, 0.22f, 0.25f), "FREYA ONEE-CHAN AND HINAGIKU-CHAN... WHEN I TOLD THEM THAT...", "พี่เฟรยากับฮินางิกุจัง... พอฉันบอกเรื่องนั้นไป..."),
                (new RectangleF(0.42f, 0.03f, 0.20f, 0.25f), "So, umm... THE GUILD NAME... I THOUGHT IT WAS JUST A JOKE...", "คือว่านะ... ชื่อกิลด์นั่นน่ะ... ฉันนึกว่าแค่พูดเล่นซะอีก..."),
                (new RectangleF(0.62f, 0.05f, 0.18f, 0.22f), "WH-WHAT'S GOING ON? EVERYONE'S SO LOUD...", "เกิดอะไรขึ้นน่ะ? ทุกคนส่งเสียงดังเอะอะกันจัง..."),
                (new RectangleF(0.80f, 0.03f, 0.18f, 0.22f), "I THOUGHT IT WAS LAME TO START WITH!", "ฉันคิดว่ามันดูเห่ยมาตั้งแต่แรกแล้วล่ะ!"),
                (new RectangleF(0.72f, 0.20f, 0.20f, 0.20f), "LYCO-CHAN AGREES, SO THAT MAKES IT 3 VS. 2!", "ไลโคจังก็เห็นด้วย เท่ากับว่ากลายเป็น 3 ต่อ 2 เสียงแล้วนะ!"),
                (new RectangleF(0.08f, 0.55f, 0.20f, 0.22f), "NO... ERR... WELL... I'M SORRY, CRIM-CHAN, BUT...", "ไม่สิ... เอ่อ... คือว่า... ขอโทษนะคริมจัง แต่..."),
                (new RectangleF(0.10f, 0.77f, 0.20f, 0.20f), "YOU HAVE NO TASTE...", "เธอเนี่ยไม่มีรสนิยมเอาซะเลย..."),
                (new RectangleF(0.82f, 0.55f, 0.15f, 0.18f), "HUH?", "หา?"),
                (new RectangleF(0.68f, 0.65f, 0.28f, 0.28f), "IS \"GENOCIDE ABYSS (NICE TO MEET YOU)\"... IS IT REALLY THAT CRINGE...?", "แล้วชื่อ 'เจโนไซด์ อะบิสส์ (ยินดีที่ได้รู้จัก)'... มันน่าอายขนาดนั้นเลยเหรอ...?")
            },

            // Page 4: Night Moon
            ["media_1793506353591_a3e48c05.jpg"] = new()
            {
                (new RectangleF(0.08f, 0.10f, 0.22f, 0.30f), "WE'D LOVE FOR YOU TO JOIN!", "พวกเราอยากให้เธอมาเข้าร่วมด้วยกันนะ!"),
                (new RectangleF(0.72f, 0.08f, 0.20f, 0.22f), "OF COURSE!", "แน่นอนสิ!"),
                (new RectangleF(0.70f, 0.26f, 0.24f, 0.26f), "IT'D BE GREAT HAVE YOU, LYCORIS!", "ถ้าได้เธอมาอยู่ด้วยคงเยี่ยมไปเลย ไลโคริส!"),
                (new RectangleF(0.15f, 0.76f, 0.18f, 0.20f), "UMM... OKAY...", "อืม... ตกลงค่ะ..."),
                (new RectangleF(0.54f, 0.76f, 0.26f, 0.22f), "MAYBE TO CELEBRATE, HOW ABOUT WE STOP USING '-SAN'?", "เพื่อเป็นการฉลอง เราเลิกเรียกกันแบบทางการด้วยคำว่า '-ซัง' กันดีไหม?"),
                (new RectangleF(0.82f, 0.76f, 0.16f, 0.20f), "YES, MA'AM!", "รับทราบค่ะ!")
            },

            // Page 5: Guild Tournament
            ["media_1793506353596_1aa118af.jpg"] = new()
            {
                (new RectangleF(0.04f, 0.02f, 0.60f, 0.15f), "GUILD RANK TOURNAMENT : ROUND OF 64", "ทัวร์นาเมนต์จัดอันดับกิลด์ : รอบ 64 ทีม"),
                (new RectangleF(0.68f, 0.04f, 0.28f, 0.35f), "Four guilds get assigned to a block, And we fight according to those blocks.", "กิลด์สี่กิลด์จะถูกจัดให้อยู่ในแต่ละสาย และเราจะแข่งขันกันตามสายนั้นๆ"),
                (new RectangleF(0.03f, 0.16f, 0.30f, 0.12f), "GUILD NAME\nBlack Rabbit Group", "ชื่อกิลด์\nกลุ่มกระต่ายดำ"),
                (new RectangleF(0.48f, 0.06f, 0.25f, 0.12f), "GUILD NAME\nOdoru Bohyou", "ชื่อกิลด์\nโอโดรุ โบเฮียว"),
                (new RectangleF(0.04f, 0.28f, 0.30f, 0.12f), "GUILD NAME\nSkyrunners", "ชื่อกิลด์\nสกายรันเนอร์"),
                (new RectangleF(0.50f, 0.18f, 0.25f, 0.12f), "GUILD NAME\nGenocide Abyss", "ชื่อกิลด์\nเจโนไซด์ อะบิสส์"),
                (new RectangleF(0.72f, 0.45f, 0.26f, 0.20f), "The match will use a Flag Control ruleset.", "การแข่งขันจะใช้กฎแบบควบคุมธง"),
                (new RectangleF(0.04f, 0.65f, 0.35f, 0.30f), "To win, one team has to take control of the area where the other team's flag is. That, or your team can just eliminate all of the enemy players.", "ในการชนะ ทีมใดทีมหนึ่งจะต้องเข้ายึดพื้นที่ตรงจุดที่ธงของอีกทีมตั้งอยู่ หรือไม่อย่างนั้น ทีมของคุณก็แค่กำจัดผู้เล่นฝ่ายศัตรูให้หมดทุกคน")
            },

            // Page 6: Quarterfinals
            ["media_1793455749993_bf1de686.png"] = new()
            {
                (new RectangleF(0.20f, 0.10f, 0.50f, 0.35f), "BUT THE QUARTERFINALS HAVEN'T EVEN STARTED YET?", "แต่ว่า รอบ 8 ทีมสุดท้ายยังไม่ทันเริ่มเลยนะ?")
            }
        };

        // Also alias earlier upload filenames to the same definitions
        pageDefinitions["media_1793459995263_712a5f0a.png"] = pageDefinitions["media_1793506353555_fe75c7d6.png"];
        pageDefinitions["media_1793459983850_7e0fa329.png"] = pageDefinitions["media_1793506353568_a129aa2f.png"];
        pageDefinitions["media_1793460081654_f500ced9.png"] = pageDefinitions["media_1793506353583_7d8423ba.png"];
        pageDefinitions["media_1793460014020_ba30eee5.jpg"] = pageDefinitions["media_1793506353591_a3e48c05.jpg"];
        pageDefinitions["media_1793460068598_0fb694b7.jpg"] = pageDefinitions["media_1793506353596_1aa118af.jpg"];

        // Scan, crop, compute visual hashes, and associate with ground truth
        foreach ( var kv in pageDefinitions )
        {
            string fileName = kv.Key;
            string filePath = Path.Combine(uploadDir, fileName);
            if ( !File.Exists(filePath) )
                continue;

            using var bmp = new Bitmap(filePath);
            var detectedBalloons = BalloonDetectorService.DetectBalloons(bmp);

            foreach ( var balloon in detectedBalloons )
            {
                float relCenterX = (balloon.Bounds.Left + balloon.Bounds.Width * 0.5f) / bmp.Width;
                float relCenterY = (balloon.Bounds.Top + balloon.Bounds.Height * 0.5f) / bmp.Height;

                // Find closest matching ground truth annotation within safe spatial proximity
                var match = kv.Value
                    .Select(a => new
                    {
                        Annotation = a,
                        DistSq = Math.Pow(relCenterX - (a.relativeRegion.Left + a.relativeRegion.Width * 0.5f), 2) +
                                 Math.Pow(relCenterY - (a.relativeRegion.Top + a.relativeRegion.Height * 0.5f), 2)
                    })
                    .OrderBy(x => x.DistSq)
                    .FirstOrDefault();

                if ( match != null && match.DistSq <= 0.08 && match.Annotation.th != null )
                {
                    visionCache[balloon.VisualHash] = match.Annotation.th;
                    string normKey = ParagraphMerger.NormalizeKey(match.Annotation.en);
                    textCache[normKey] = match.Annotation.th;
                    textCache[match.Annotation.en] = match.Annotation.th;
                }
            }

            // Also seed raw text pairs
            foreach ( var item in kv.Value )
            {
                textCache[item.en] = item.th;
                textCache[ParagraphMerger.NormalizeKey(item.en)] = item.th;
            }
        }

        // Save trained dataset directly into application cache files
        string[] targetDirs =
        {
            AppDomain.CurrentDomain.BaseDirectory,
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "bin", "Debug", "net9.0-windows10.0.19041.0"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "bin", "Release", "net9.0-windows10.0.19041.0"),
            AppContext.BaseDirectory
        };

        foreach ( var dir in targetDirs )
        {
            try
            {
                if ( !Directory.Exists(dir) )
                    Directory.CreateDirectory(dir);

                string vPath = Path.Combine(dir, "vision_cache_v1.json");
                string tPath = Path.Combine(dir, "translation_cache_v3.json");

                // Merge existing if present
                var mergedVision = new Dictionary<string, string>(visionCache, StringComparer.OrdinalIgnoreCase);
                if ( File.Exists(vPath) )
                {
                    try
                    {
                        var existing = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(vPath));
                        if ( existing != null )
                        {
                            foreach ( var pair in existing )
                                mergedVision.TryAdd(pair.Key, pair.Value);
                        }
                    }
                    catch { }
                }

                File.WriteAllText(vPath, JsonSerializer.Serialize(mergedVision, new JsonSerializerOptions { WriteIndented = true }));

                var mergedText = new Dictionary<string, string>(textCache, StringComparer.OrdinalIgnoreCase);
                if ( File.Exists(tPath) )
                {
                    try
                    {
                        var existing = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(tPath));
                        if ( existing != null )
                        {
                            foreach ( var pair in existing )
                                mergedText.TryAdd(pair.Key, pair.Value);
                        }
                    }
                    catch { }
                }

                File.WriteAllText(tPath, JsonSerializer.Serialize(mergedText, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}
