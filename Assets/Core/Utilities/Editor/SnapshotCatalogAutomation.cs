using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Callbacks;
using UnityEngine;

public static class SnapshotCatalogAutomation
{
    private const string CatalogAssetPath =
        "Assets/Battle/Simulation/Snapshots/SnapshotAotCatalog.cs";

    // Change this to an absolute path if Unity cannot
    // find Python through your system PATH.
    private const string PythonExecutable = "python";

    private static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName;

    private static string CatalogFullPath => Path.Combine(ProjectRoot, CatalogAssetPath);

    [DidReloadScripts]
    private static void OnScriptsReloaded()
    {
        EditorApplication.delayCall += Regenerate;
    }

    private static void Regenerate()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            EditorApplication.delayCall += Regenerate;
            return;
        }

        try
        {
            string previous = File.Exists(CatalogFullPath)
                ? File.ReadAllText(CatalogFullPath)
                : null;

            RunGenerator(checkOnly: false);

            string current = File.ReadAllText(CatalogFullPath);

            if (previous == current)
                return;

            // Compile the newly generated registrations.
            AssetDatabase.ImportAsset(CatalogAssetPath, ImportAssetOptions.ForceUpdate);

            UnityEngine.Debug.Log("[Snapshots] AOT catalog regenerated.");
        }
        catch (Exception exception)
        {
            UnityEngine.Debug.LogError("[Snapshots] AOT generation failed:\n" + exception);
        }
    }

    public static void ValidateForBuild()
    {
        // Never generate new C# source in the middle
        // of a build. Verify that compilation has
        // already used the latest catalog instead.
        RunGenerator(checkOnly: true);
    }

    private static void RunGenerator(bool checkOnly)
    {
        string script = Path.Combine(ProjectRoot, "Tools", "generate_snapshot_catalog.py");

        var startInfo = new ProcessStartInfo
        {
            FileName = PythonExecutable,
            Arguments = $"\"{script}\"" + (checkOnly ? " --check" : ""),
            WorkingDirectory = ProjectRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using (Process process = Process.Start(startInfo))
        {
            if (process == null)
                throw new InvalidOperationException("Could not start Python.");

            string output = process.StandardOutput.ReadToEnd();
            string errors = process.StandardError.ReadToEnd();

            process.WaitForExit();

            if (process.ExitCode != 0)
                throw new InvalidOperationException(
                    $"Snapshot generator failed:\n{output}\n{errors}"
                );
        }
    }
}

public sealed class SnapshotCatalogBuildValidator : IPreprocessBuildWithReport
{
    public int callbackOrder => -1000;

    public void OnPreprocessBuild(BuildReport report)
    {
        try
        {
            SnapshotCatalogAutomation.ValidateForBuild();
        }
        catch (Exception exception)
        {
            throw new BuildFailedException(
                "Snapshot AOT catalog is outdated or "
                    + "generation validation failed.\n"
                    + exception.Message
            );
        }
    }
}
