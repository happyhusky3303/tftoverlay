using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Web.Script.Serialization;
using Tesseract;

internal delegate string RecognizeCrop(byte[] bytes, bool digitsOnly);

internal static class TftScreenshot
{
    private static int Main(string[] args)
    {
        bool live = args.Length > 0 && args[0] == "--live";
        bool preview = args.Length > 0 && args[0] == "--preview";
        int positionalCount = args.Length;
        int overlayPort = 0;
        Uri postUrl = null;
        while ((live || preview) && positionalCount >= 4)
        {
            string option = args[positionalCount - 2];
            string value = args[positionalCount - 1];
            if (option == "--overlay-port")
            {
                if (overlayPort != 0 || !int.TryParse(value, out overlayPort) || overlayPort < 1 || overlayPort > 65535)
                {
                    Console.Error.WriteLine("--overlay-port requires one port from 1 to 65535.");
                    return 2;
                }
            }
            else if (live && option == "--post-url")
            {
                if (postUrl != null || !Uri.TryCreate(value, UriKind.Absolute, out postUrl) ||
                    (postUrl.Scheme != Uri.UriSchemeHttp && postUrl.Scheme != Uri.UriSchemeHttps) ||
                    postUrl.UserInfo.Length != 0 || postUrl.Fragment.Length != 0)
                {
                    Console.Error.WriteLine("--post-url requires one absolute HTTP or HTTPS URL without credentials or a fragment.");
                    return 2;
                }
            }
            else
                break;

            positionalCount -= 2;
        }
        if ((positionalCount != 2 && !(live && positionalCount == 3)) ||
            ((live || preview) && (args[1].StartsWith("--", StringComparison.Ordinal) ||
                                  (positionalCount == 3 && args[2].StartsWith("--", StringComparison.Ordinal)))))
        {
            Console.Error.WriteLine("Usage: TftScreenshot.exe <screenshot.png> <tessdata directory>");
            Console.Error.WriteLine("       TftScreenshot.exe --live <tessdata directory> [local player name] [--post-url URL] [--overlay-port PORT]");
            Console.Error.WriteLine("       TftScreenshot.exe --preview <snapshot.json> [--overlay-port PORT]");
            return 2;
        }

        try
        {
            if (preview)
            {
                string json = File.ReadAllText(args[1]);
                new JavaScriptSerializer().DeserializeObject(json);
                TftOverlayServer.Preview(overlayPort == 0 ? 8765 : overlayPort, json);
                return 0;
            }

            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            WithOcr(args[1], recognize =>
            {
                if (live)
                {
                    using (var overlay = overlayPort == 0 ? null : new TftOverlayServer(overlayPort))
                    using (var publisher = new TftSnapshotPublisher(postUrl, overlay))
                        TftLiveCapture.Run(recognize, positionalCount == 3 ? args[2] : null, publisher);
                }
                else
                    Console.WriteLine(ReadScreenshot(args[0], recognize));
            });
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    internal static void WithOcr(string tessdata, Action<RecognizeCrop> action)
    {
        using (var names = new TesseractEngine(tessdata, "vie+eng"))
        using (var numbers = new TesseractEngine(tessdata, "eng"))
        {
            if (!numbers.SetVariable("tessedit_char_whitelist", "0123456789"))
                throw new InvalidOperationException("Could not configure digit recognition.");

            action((bytes, digitsOnly) =>
            {
                TesseractEngine engine = digitsOnly ? numbers : names;
                using (var pix = Pix.LoadFromMemory(bytes))
                using (var page = engine.Process(pix, PageSegMode.SingleLine))
                    return page.GetText();
            });
        }
    }

    internal static string ReadScreenshot(string path, RecognizeCrop recognize)
    {
        using (var image = new Bitmap(path))
        {
            if (image.Width != 1919 || image.Height != 1079)
                throw new ArgumentException("The screenshot profile expects 1919 x 1079 pixels.");
            return Read(image, recognize, FindLocalRow(image), null, true);
        }
    }

    internal static int FindLocalRow(Bitmap image)
    {
        int bestRow = -1;
        int bestPixels = 0;
        int secondBestPixels = 0;
        for (int row = 0; row < 8; row++)
        {
            int y = 199 + row * 80;
            int topGoldPixels = 0;
            int bottomGoldPixels = 0;
            for (int py = y - 19; py <= y + 27; py++)
            {
                if (py > y - 17 && py < y + 20)
                    continue;
                for (int x = 1795; x < 1821; x++)
                {
                    Color pixel = image.GetPixel(x, py);
                    if (pixel.R >= 130 && pixel.R - pixel.G >= 15 && pixel.G - pixel.B >= 30 &&
                        pixel.R - pixel.B >= 75)
                    {
                        if (py < y)
                            topGoldPixels++;
                        else
                            bottomGoldPixels++;
                    }
                }
            }

            int goldPixels = Math.Min(topGoldPixels, bottomGoldPixels);
            if (goldPixels > bestPixels)
            {
                secondBestPixels = bestPixels;
                bestPixels = goldPixels;
                bestRow = row;
            }
            else
                secondBestPixels = Math.Max(secondBestPixels, goldPixels);
        }
        return bestPixels >= 20 && bestPixels > secondBestPixels * 2 ? bestRow : -1;
    }

    internal static string Read(Bitmap image, RecognizeCrop recognize, int localRow, string localName, bool screenshot)
    {
        if (localRow < 0)
            return null;

        int? localHealth = ReadNumber(image, 1793, 194 + localRow * 80, 29, 23, recognize);
        bool localDead = localHealth == 0;
        int? gold = localDead ? null : ReadNumber(image, 1022, 887, 19, 23, recognize);
        int? localLevel = localDead
            ? ReadNumber(image, 1897, 230 + localRow * 80, 13, 14, recognize)
            : ReadNumber(image, 383, 885, 15, 22, recognize);
        if (!screenshot && (!localHealth.HasValue || localLevel.GetValueOrDefault() < 1 || (!localDead && !gold.HasValue)))
            return null;

        if (screenshot && !localDead)
            localName = ReadCrop(image, 967, 445, 85, 18, recognize);

        var players = new object[8];
        for (int row = 0; row < players.Length; row++)
        {
            int y = 199 + row * 80 + (row > localRow ? 11 : 0);
            bool local = row == localRow;
            string name = local ? localName : ReadCrop(image, 1714, y - 10, 108, 20, recognize);
            int? health = local ? localHealth : ReadNumber(image, 1828, y - 8, 23, 16, recognize);
            int? level = local ? localLevel : ReadNumber(image, 1896, y + 22, 13, 14, recognize);
            if (!local && !level.HasValue)
            {
                // The player being viewed can have a leaderboard row shifted left.
                int? shiftedLevel = ReadNumber(image, 1877, y + 22, 13, 14, recognize);
                if (shiftedLevel.GetValueOrDefault() > 0)
                {
                    int? shiftedHealth = ReadNumber(image, 1820, y - 8, 13, 16, recognize);
                    if (shiftedHealth.HasValue)
                    {
                        health = shiftedHealth;
                        level = shiftedLevel;
                    }
                }
            }
            string condition = health.HasValue ? (health.Value == 0 ? "dead" : "alive") : null;
            players[row] = new { name = name, health = health, level = level, condition = condition };
        }

        int? streakCount = localDead ? null : ReadNumber(image, 1141, 879, 16, 24, recognize);
        return new JavaScriptSerializer().Serialize(new
        {
            gold = gold,
            streak = new { count = streakCount, type = ReadStreakType(image, streakCount) },
            players = players
        });
    }

    private static string ReadStreakType(Bitmap image, int? count)
    {
        if (!count.HasValue)
            return null;
        if (count.Value == 0)
            return "draw";

        const int minimumColorPixels = 20;
        int orange = 0;
        int blue = 0;
        // Sample the center of the flame to avoid the surrounding HUD.
        for (int y = 882; y < 900; y++)
        {
            for (int x = 1108; x < 1123; x++)
            {
                Color pixel = image.GetPixel(x, y);
                if (pixel.R >= 110 && pixel.R - pixel.G >= 25 && pixel.G - pixel.B >= 20)
                    orange++;
                else if (pixel.B >= 90 && pixel.B - pixel.R >= 40 && pixel.G - pixel.R >= 20)
                    blue++;
            }
        }

        if (orange >= minimumColorPixels && orange > blue * 2)
            return "win";
        if (blue >= minimumColorPixels && blue > orange * 2)
            return "lose";
        return null;
    }

    private static int? ReadNumber(Bitmap image, int x, int y, int width, int height, RecognizeCrop recognize)
    {
        int value;
        return int.TryParse(ReadCrop(image, x, y, width, height, recognize, true), out value)
            ? (int?)value
            : null;
    }

    private static string ReadCrop(Bitmap image, int x, int y, int width, int height, RecognizeCrop recognize, bool digitsOnly = false)
    {
        const int scale = 4;
        const int border = 12;
        using (var crop = image.Clone(new Rectangle(x, y, width, height), PixelFormat.Format24bppRgb))
        using (var enlarged = new Bitmap(width * scale + border * 2, height * scale + border * 2))
        using (var graphics = Graphics.FromImage(enlarged))
        using (var buffer = new MemoryStream())
        {
            graphics.Clear(Color.White);
            int threshold = digitsOnly ? 142 : 175;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(crop, new Rectangle(border, border, width * scale, height * scale));
            for (int py = border; py < enlarged.Height - border; py++)
            for (int px = border; px < enlarged.Width - border; px++)
            {
                Color pixel = enlarged.GetPixel(px, py);
                bool foreground = Math.Min(pixel.R, Math.Min(pixel.G, pixel.B)) >= threshold;
                enlarged.SetPixel(px, py, foreground ? Color.Black : Color.White);
            }
            enlarged.Save(buffer, System.Drawing.Imaging.ImageFormat.Png);
            string result = (recognize(buffer.ToArray(), digitsOnly) ?? "").Trim();
            return result.Length == 0 ? null : result;
        }
    }
}
