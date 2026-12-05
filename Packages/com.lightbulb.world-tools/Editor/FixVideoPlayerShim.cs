using System;
using System.IO;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Lightbulb.WorldTools
{
    internal static class FixVideoPlayerShim
    {
        private const string MenuPath = "Tools/Lightbulb/Fix VideoPlayerShim URL Resolver";
        private const string LogPrefix = "[Lightbulb] ";
        private const string DialogTitle = "VideoPlayerShim URL Resolver";

        [Serializable]
        private sealed class PackageManifest
        {
            public string name = null;
            public string version = null;
        }

        [MenuItem(MenuPath)]
        private static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer)
            {
                Report("Repair unavailable", "Wait until Unity is idle and outside Play Mode, then run the repair.", true);
                return;
            }

            string backup;
            VideoPlayerShimResolverRepair.Outcome outcome;
            string assetPath = "Packages/" + VideoPlayerShimResolverRepair.PackageName + "/" +
                VideoPlayerShimResolverRepair.ResolverRelativePath;
            try
            {
                var package = PackageInfo.FindForAssetPath("Packages/" + VideoPlayerShimResolverRepair.PackageName);
                if (package == null || package.name != VideoPlayerShimResolverRepair.PackageName)
                {
                    Report("Repair unavailable", "Install VideoPlayerShim in this project to run the repair.", true);
                    return;
                }
                if (package.source != PackageSource.Embedded)
                {
                    Report("Repair unavailable", "This repair requires an embedded VideoPlayerShim package in the project.", true);
                    return;
                }

                var manifest = JsonUtility.FromJson<PackageManifest>(
                    File.ReadAllText(Path.Combine(package.resolvedPath, "package.json")));
                if (manifest == null || manifest.name != package.name || manifest.version != package.version)
                    throw new InvalidOperationException("VideoPlayerShim's package metadata does not match Unity's registration.");

                if (!AssetDatabase.IsOpenForEdit(assetPath, out string reason, StatusQueryOptions.ForceUpdate))
                    throw new InvalidOperationException("The resolver is not open for editing. " + reason);

                outcome = VideoPlayerShimResolverRepair.Apply(
                    Path.GetDirectoryName(Application.dataPath), package.resolvedPath, out backup);
            }
            catch (Exception exception)
            {
                Report("Repair failed", exception.Message, true);
                return;
            }

            if (outcome == VideoPlayerShimResolverRepair.Outcome.AlreadyRepaired)
            {
                Report("Already repaired", "This resolver already has a recognized repair.");
                return;
            }
            if (outcome == VideoPlayerShimResolverRepair.Outcome.Unsuitable)
            {
                Report("Repair unavailable", "The installed resolver uses unfamiliar code. No files were changed.", true);
                return;
            }

            string recovery = "\n\nOriginal backup\n" + backup +
                "\n\nTo restore it, close Unity and copy the backup over " + assetPath + ".";
            try
            {
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception exception)
            {
                Report("Repair saved, import failed",
                    "Refresh or reopen the project to import the repaired resolver. " + exception.Message + recovery, true);
                return;
            }

            Report("Repair applied", "Direct streams bypass yt-dlp. The resolver now stops when yt-dlp fails." + recovery);
        }

        private static void Report(string result, string message, bool warning = false)
        {
            string summary = result + ". " + message;
            if (warning)
                Debug.LogWarning(LogPrefix + DialogTitle + ". " + summary);
            else
                Debug.Log(LogPrefix + DialogTitle + ". " + summary);
            EditorUtility.DisplayDialog(DialogTitle + " — " + result, message, "OK");
        }
    }
}
