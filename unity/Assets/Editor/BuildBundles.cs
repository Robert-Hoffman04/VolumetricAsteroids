// NEVER COMPILED. Open this project once with 2019.4 and once with 6000, and run this from the menu each time.
using System.IO;
using UnityEditor;
using UnityEngine;

public static class BuildBundles
{
    [MenuItem("Volumetric Asteroids/Build shader bundle")]
    public static void Build()
    {
        Directory.CreateDirectory("Bundles");
        var b = new AssetBundleBuild
        {
            assetBundleName = "volasteroids-" + (Application.unityVersion.StartsWith("2019.4") ? "2019.4" : "6000"),
            assetNames = new[] { "Assets/Shaders/VolumetricAsteroidRock.shader" }
        };
        // copy the result to GameData/VolumetricAsteroids/Shaders
        BuildPipeline.BuildAssetBundles("Bundles", new[] { b }, BuildAssetBundleOptions.ForceRebuildAssetBundle, BuildTarget.StandaloneWindows64);
    }
}
