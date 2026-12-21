using LiveBackdrop.Core.Diagnostics;
using Microsoft.ML.OnnxRuntime;

namespace LiveBackdrop.App.Platform;

/// <summary>
/// Makes NPU execution providers that Windows has already installed visible to
/// our copy of ONNX Runtime. On Copilot+ PCs Windows ML installs the chip
/// vendor's provider (Qualcomm QNN, Intel OpenVINO, AMD Vitis AI) as a system
/// package; we find those packages and register their provider libraries.
/// Nothing is downloaded. If none are found, or one won't load, the AI just
/// runs on the GPU as before.
/// </summary>
public static class NpuProviders
{
    private static readonly object Gate = new();
    private static IReadOnlyList<string>? _registered;

    public static IReadOnlyList<string> RegisterInstalled(ILogger log)
    {
        lock (Gate)
        {
            if (_registered is not null) return _registered;
            var names = new List<string>();
            try
            {
                var pm = new Windows.Management.Deployment.PackageManager();
                foreach (var p in pm.FindPackagesForUser(string.Empty))
                {
                    string name;
                    try { name = p.Id.Name; } catch { continue; }
                    if (!name.Contains("WinML", StringComparison.OrdinalIgnoreCase)) continue;
                    string? dir;
                    try { dir = p.InstalledLocation?.Path; } catch { continue; }
                    if (dir is null || !Directory.Exists(dir)) continue;
                    foreach (var dll in Directory.EnumerateFiles(dir, "onnxruntime_providers_*.dll", SearchOption.AllDirectories))
                    {
                        var file = Path.GetFileNameWithoutExtension(dll);
                        if (file.EndsWith("_shared", StringComparison.OrdinalIgnoreCase)) continue; // helper, not a provider
                        try
                        {
                            OrtEnv.Instance().RegisterExecutionProviderLibrary(file, dll);
                            names.Add(file);
                            log.Info($"NPU: registered {file} from {name}");
                        }
                        catch (Exception ex) { log.Warn($"NPU: couldn't load {file} from {name}: {ex.Message}"); }
                    }
                }
            }
            catch (Exception ex) { log.Warn("NPU: couldn't look for installed providers: " + ex.Message); }
            if (names.Count == 0) log.Info("NPU: no NPU providers installed by Windows were found.");
            return _registered = names;
        }
    }
}
