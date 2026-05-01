// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace SimpleTwain.Bridge;

/// <summary>Extracts the embedded SimpleTwain.Host.x86.exe (and its
/// dependencies) from this assembly's resources to a versioned per-user
/// directory. Versioned path = clean upgrades; we never overwrite an
/// existing version's bits while a previous version's host might still be
/// running.</summary>
internal static class HostExtractor
{
    private const string ResourcePrefix = "SimpleTwain.HostBinaries.";
    private const string HostExeName = "SimpleTwain.Host.x86.exe";

    // Serialize first-extract across threads/processes within this user.
    // Process-wide lock handles in-process races; the named mutex handles
    // cross-process (e.g. two .NET test runners or two consumer apps both
    // installing the host on first run).
    private static readonly object InProcessLock = new();
    private const string CrossProcessMutexName = @"Local\SimpleTwain.HostExtractor.v1";

    /// <summary>Idempotently extract embedded host binaries and return the
    /// path to the host exe. Subsequent calls within the same version
    /// short-circuit if the exe already exists. Concurrent callers (in
    /// the same or different processes) are serialized: the slow caller
    /// waits, then sees the file already extracted by the fast caller.</summary>
    public static string EnsureExtracted()
    {
        var asm = typeof(HostExtractor).Assembly;
        var version = asm.GetName().Version?.ToString() ?? "0.0.0.0";
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var hostDir = Path.Combine(localAppData, "SimpleTwain", "host", version);
        var hostExe = Path.Combine(hostDir, HostExeName);

        if (File.Exists(hostExe))
            return hostExe;

        lock (InProcessLock)
        {
            if (File.Exists(hostExe)) return hostExe;

            using var mutex = new System.Threading.Mutex(initiallyOwned: false, CrossProcessMutexName);
            try { mutex.WaitOne(); }
            catch (System.Threading.AbandonedMutexException) { /* claimed */ }

            try
            {
                if (File.Exists(hostExe)) return hostExe;

                Directory.CreateDirectory(hostDir);

                var resourceNames = asm.GetManifestResourceNames();
                var found = false;
                foreach (var resourceName in resourceNames)
                {
                    if (!resourceName.StartsWith(ResourcePrefix, StringComparison.Ordinal))
                        continue;
                    var fileName = resourceName.Substring(ResourcePrefix.Length);
                    var outPath = Path.Combine(hostDir, fileName);
                    ExtractOne(asm, resourceName, outPath);
                    if (string.Equals(fileName, HostExeName, StringComparison.OrdinalIgnoreCase))
                        found = true;
                }

                if (!found)
                    throw new TwainHostException(
                        $"Embedded host '{HostExeName}' not found in this assembly. " +
                        "This usually means SimpleTwain was built without the host project (check the build target 'EmbedHostExecutable').");
            }
            finally
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }

        return hostExe;
    }

    /// <summary>List embedded host resource names -- used by tests and
    /// diagnostics.</summary>
    public static IReadOnlyList<string> ListEmbeddedHostFiles()
    {
        var asm = typeof(HostExtractor).Assembly;
        var list = new List<string>();
        foreach (var name in asm.GetManifestResourceNames())
            if (name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
                list.Add(name.Substring(ResourcePrefix.Length));
        return list;
    }

    private static void ExtractOne(Assembly asm, string resourceName, string outPath)
    {
        using var stream = asm.GetManifestResourceStream(resourceName);
        if (stream is null) return;
        // Atomic write: temp file + rename. Avoids half-extracted exes on
        // process kill.
        var tmp = outPath + ".part";
        using (var output = File.Create(tmp))
            stream.CopyTo(output);
        if (File.Exists(outPath)) File.Delete(outPath);
        File.Move(tmp, outPath);
    }
}
