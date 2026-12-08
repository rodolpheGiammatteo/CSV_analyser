using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace CsvAnalyser.App.Services;

public enum InstallOutcome
{
    Installed,

    /// <summary>The folder of the exe cannot be written (Program Files…): the download page is offered instead.</summary>
    NoWriteAccess,
}

/// <summary>
/// Replaces the running exe by the one of a newer release: downloaded next to it, checked (size and SHA-256 given by
/// GitHub), then the running exe is renamed "….old.exe" (Windows allows renaming a running program, not overwriting
/// it) and the new one takes its name; the old copy is deleted at the next start. Only for the published single-file
/// exe (<see cref="ReplaceableExe"/>), not for a build run from Visual Studio or <c>dotnet run</c>.
/// </summary>
public static class UpdateInstaller
{
    /// <summary>The exe that would be replaced, or null when the program is not the published single file.</summary>
    public static string? ReplaceableExe
    {
        get
        {
            string? path = Environment.ProcessPath;
            if (path is null || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return null;
#pragma warning disable IL3000 // empty in a single-file app: that is what is tested
            return string.IsNullOrEmpty(typeof(UpdateInstaller).Assembly.Location) ? path : null;
#pragma warning restore IL3000
        }
    }

    private static string OldCopy(string exe) => Path.ChangeExtension(exe, ".old.exe");

    /// <summary>At startup: deletes the copy left by the last update (retried a few times while it is still closing).</summary>
    public static void DeleteOldCopyLater()
    {
        if (ReplaceableExe is not { } exe || !File.Exists(OldCopy(exe)))
            return;
        _ = Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    File.Delete(OldCopy(exe));
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(1000);
                }
            }
        });
    }

    /// <summary>Downloads <paramref name="asset"/>, checks it and puts it in place of the running exe.</summary>
    /// <exception cref="InvalidOperationException">Not the published exe, or the file downloaded is not the one expected.</exception>
    public static async Task<InstallOutcome> InstallAsync(UpdateAsset asset, string currentVersion, IProgress<double>? progress, CancellationToken ct = default)
    {
        string exe = ReplaceableExe ?? throw new InvalidOperationException(L.T("Cette copie du programme ne peut pas se remplacer elle-même."));
        string download = exe + ".download";
        FileStream file;
        try
        {
            file = new FileStream(download, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        }
        catch (UnauthorizedAccessException)
        {
            return InstallOutcome.NoWriteAccess;
        }
        try
        {
            using (file)
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                http.DefaultRequestHeaders.UserAgent.ParseAdd($"CsvAnalyser/{currentVersion}");
                using var response = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                long total = asset.Size > 0 ? asset.Size : response.Content.Headers.ContentLength ?? -1;
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                var buffer = new byte[1 << 16];
                long done = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, ct)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    hash.AppendData(buffer, 0, read);
                    done += read;
                    if (total > 0)
                        progress?.Report(Math.Min(1, (double)done / total));
                }
                if (asset.Size > 0 && done != asset.Size)
                    throw new InvalidOperationException(L.F("Téléchargement incomplet ({0:N0} octets sur {1:N0}).", done, asset.Size));
                string sha = Convert.ToHexString(hash.GetHashAndReset());
                if (asset.Sha256 is { } expected && !sha.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(L.T("Le fichier téléchargé n'est pas celui publié (empreinte SHA-256 différente)."));
            }

            // The running exe moves aside; it comes back if the new one cannot take its place.
            string old = OldCopy(exe);
            if (File.Exists(old))
                File.Delete(old);
            File.Move(exe, old);
            try
            {
                File.Move(download, exe);
            }
            catch
            {
                File.Move(old, exe);
                throw;
            }
            return InstallOutcome.Installed;
        }
        catch (UnauthorizedAccessException)
        {
            return InstallOutcome.NoWriteAccess;
        }
        finally
        {
            try
            {
                File.Delete(download);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
