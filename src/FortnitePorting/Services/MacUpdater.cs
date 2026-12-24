using System.Diagnostics;
using System.Security.Cryptography;
using FortnitePorting.Models;
using FortnitePorting.Models.API;
using FortnitePorting.Models.API.Responses;
using Serilog;

namespace FortnitePorting.Services;

/// <summary>
/// The macOS half of <see cref="UpdateService"/>: a release is a .dmg, and what gets replaced is the whole .app.
/// Everything that can go wrong is tried while the app is still open; the swap itself is two renames after it quits.
/// </summary>
public static class MacUpdater
{
    /// <summary>Given to the old app when the swap failed, so that it opens instead of trying again.</summary>
    public const string UPDATE_FAILED_ARGUMENT = "--update-failed";

    public const string RELEASES_URL = $"https://github.com/{GitHubAPI.MAC_REPOSITORY}/releases/latest";

    private const string BundleIdentifier = "app.fortniteporting.FortnitePorting";
    private const string RuntimeInBundle = "/Contents/Resources/runtime/";

    /// <summary>The .app this process runs from; null in a build started outside one.</summary>
    public static string? BundlePath { get; } =
        Environment.ProcessPath is { } path && path.IndexOf(".app" + RuntimeInBundle, StringComparison.Ordinal) is var index and >= 0
            ? path[..(index + ".app".Length)]
            : null;

    // beside the app: a rename only replaces it in one step within one volume
    private static string StagingFolder => Path.Combine(Path.GetDirectoryName(BundlePath)!, ".FortnitePorting-update");

    /// <summary>Why this copy cannot be replaced, or null.</summary>
    public static async Task<string?> FindObstacleAsync()
    {
        if (BundlePath is not { } bundle)
            return "This copy of Fortnite Porting is not an app that can be updated.";

        // macOS runs an app straight from a download or a disk image in a read-only place
        var folder = Path.GetDirectoryName(bundle)!;
        if (!FileSystemExtensions.CanWriteToDirectory(folder) || await RunAsync("/bin/test", ["-w", bundle]) is not null)
            return $"A new version is out, but this copy cannot be replaced in {folder}. Move Fortnite Porting to Applications and open it from there, or get the new version from GitHub.";

        return null;
    }

    /// <summary>Checks the disk image and puts its app next to the installed one. Returns that app, or throws <see cref="UpdateException"/>.</summary>
    public static async Task<string> StageAsync(string image, RepositoryVersion update, CancellationToken cancellationToken)
    {
        await VerifyDigestAsync(image, update.Digest, cancellationToken);

        var staging = StagingFolder;
        var mount = Path.Combine(staging, "image");
        var app = Path.Combine(staging, "FortnitePorting.app");
        Discard();
        Directory.CreateDirectory(mount);

        try
        {
            await RequireAsync("The update could not be opened.", "/usr/bin/hdiutil",
                ["attach", image, "-readonly", "-nobrowse", "-noautoopen", "-noverify", "-mountpoint", mount], cancellationToken);
            try
            {
                var source = Directory.EnumerateDirectories(mount, "*.app").FirstOrDefault()
                    ?? throw new UpdateException("The update does not contain the app.");
                await RequireAsync("The update could not be copied.", "/usr/bin/ditto", [source, app], cancellationToken);
            }
            finally
            {
                await RunAsync("/usr/bin/hdiutil", ["detach", mount, "-force"]);
            }

            await RequireAsync("The update is damaged.", "/usr/bin/codesign", ["--verify", "--deep", "--strict", app], cancellationToken);

            if (await ReadInfoAsync(app, "CFBundleIdentifier") != BundleIdentifier)
                throw new UpdateException("The update does not contain Fortnite Porting.");

            // a release whose app does not say it is newer would be offered again at every start
            var version = await ReadInfoAsync(app, "CFBundleShortVersionString");
            if (!FPVersion.TryParse(version, null, out var staged) || staged <= Globals.Version)
                throw new UpdateException($"The release {update.Version.GetDisplayString()} contains version {version}, which is not newer than this one.");

            await RequireAsync("The new version does not start on this Mac.", Path.Combine(app, "Contents/MacOS/FortnitePortingLauncher"),
                ["--probe-runtime"], cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return app;
        }
        catch
        {
            Discard();
            throw;
        }
    }

    /// <summary>Starts the script that waits for this process to end, swaps the apps and opens the new one.</summary>
    public static bool TryStartSwap(string stagedApp, string log)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "/bin/sh",
                ArgumentList = { "-c", SwapScript, "fortniteporting-update", Environment.ProcessId.ToString(), stagedApp, BundlePath!, log, UPDATE_FAILED_ARGUMENT },
                WorkingDirectory = "/"
            });
            return process is not null;
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to start the updater");
            Discard();
            return false;
        }
    }

    private const string SwapScript =
        """
        pid=$1 new=$2 app=$3 failed=$5
        staging=$(dirname "$new") old="$staging/old.app"
        exec >>"$4" 2>&1 </dev/null
        say() { echo "$(date '+%Y-%m-%d %H:%M:%S') $*"; }
        say "replacing $app"

        tries=0
        while kill -0 "$pid" 2>/dev/null; do
            tries=$((tries + 1))
            if [ "$tries" -gt 300 ]; then say "the app did not quit; nothing was changed"; rm -rf "$staging"; exit 1; fi
            sleep 0.2
        done

        if mv "$app" "$old"; then
            if mv "$new" "$app"; then
                if open -n "$app"; then say "done"; rm -rf "$staging"; exit 0; fi
                say "the new version did not open"
                mv "$app" "$new"
            fi
            mv "$old" "$app" || { say "the previous version is in $old"; exit 1; }
        fi
        say "the update failed; opening the previous version"
        rm -rf "$staging"
        open -n "$app" --args "$failed"
        exit 1
        """;

    private static void Discard()
    {
        try
        {
            if (Directory.Exists(StagingFolder))
                Directory.Delete(StagingFolder, true);
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not remove {Folder}", StagingFolder);
        }
    }

    private static async Task VerifyDigestAsync(string image, string? digest, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(image);
        var actual = $"sha256:{Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken))}";
        if (string.Equals(actual, digest, StringComparison.OrdinalIgnoreCase))
            return;

        Log.Error("The update's checksum is {Actual}, GitHub has {Expected}", actual, digest);
        throw new UpdateException("The update was not downloaded correctly.");
    }

    private static async Task<string> ReadInfoAsync(string app, string key)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "/usr/bin/plutil",
            ArgumentList = { "-extract", key, "raw", "-o", "-", Path.Combine(app, "Contents/Info.plist") },
            RedirectStandardOutput = true
        })!;
        var value = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return value.Trim();
    }

    private static async Task RequireAsync(string message, string program, string[] arguments, CancellationToken cancellationToken)
    {
        if (await RunAsync(program, arguments, cancellationToken) is not { } error)
            return;

        Log.Error("{Program} failed: {Error}", program, error);
        throw new UpdateException(message);
    }

    // null when the program succeeded, else what it said
    private static async Task<string?> RunAsync(string program, string[] arguments, CancellationToken cancellationToken = default)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? null : $"exit code {process.ExitCode}. {await error} {await output}".Trim();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            return "it took longer than 3 minutes";
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }
}

public class UpdateException(string message) : Exception(message);
