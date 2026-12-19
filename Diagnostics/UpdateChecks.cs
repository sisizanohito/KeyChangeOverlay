using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

static class UpdateChecks
{
    public static int Run()
    {
        string dir = Directory.CreateTempSubdirectory("KCO-test-").FullName;
        try
        {
            string tag = "v999.0.0";
            string name = "KeyChangeOverlay-999.0.0-win-x64.zip";
            string Json(bool preview) => JsonSerializer.Serialize(new {
                tag_name = tag, draft = false, prerelease = preview,
                assets = new[] { new { name, digest = "sha256:" + new string('0',64),
                    browser_download_url = $"https://github.com/sisizanohito/KeyChangeOverlay/releases/download/{tag}/{name}" } }
            });
            var next = Updater.Parse(Json(false)) ?? throw new Exception("Missing update");
            if (Updater.Parse(Json(true)) != null || Updater.Parse(Json(false).Replace(tag,"v0.0.1")) != null)
                throw new Exception("Unexpected update");
            string stage = Directory.CreateDirectory(Path.Combine(dir, "stage")).FullName;
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                foreach (string file in Updater.Files)
                {
                    File.WriteAllText(Path.Combine(dir, file), "old");
                    zip.CreateEntryFromFile(Path.Combine(AppContext.BaseDirectory, file), file);
                }
            byte[] data = stream.ToArray();
            try { Updater.Extract(data, next, stage); throw new Exception("Bad hash accepted"); }
            catch (InvalidDataException) { }
            Updater.Extract(data, next with {
                Digest = Convert.ToHexString(SHA256.HashData(data)),
                Version = Assembly.GetExecutingAssembly().GetName().Version!
            }, stage);
            try { Updater.Replace(dir, stage, () => throw new IOException("test")); }
            catch (IOException ex) when (ex.Message == "test") { }
            foreach (string file in Updater.Files)
                if (File.ReadAllText(Path.Combine(dir, file)) != "old") throw new Exception("Rollback failed");
            Updater.Replace(dir, stage, () => {});
            foreach (string file in Updater.Files)
                if (!File.ReadAllBytes(Path.Combine(dir, file)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(stage,file))))
                    throw new Exception("Replacement failed");
            Console.WriteLine("Update checks passed.");
            return 0;
        }
        finally { Directory.Delete(dir, true); }
    }
}
