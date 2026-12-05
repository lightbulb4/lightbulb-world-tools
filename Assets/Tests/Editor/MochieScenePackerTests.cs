using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Lightbulb.WorldTools.Tests
{
    // Run against the installed Mochie Standard integration in the development project.
    // Mochie is an optional integration and is never distributed in the World Tools package.
    public class MochieScenePackerTests
    {
        private const string MobileShaderName = "Mochie/Standard Mobile";
        private Scene previous;
        private Scene scene;
        private string root;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            if (Shader.Find("Mochie/Standard") == null) Assert.Ignore("Install Mochie Standard to run native packer integration tests.");
            string name = "__LightbulbPackingTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            root = "Assets/" + name;
            previous = SceneManager.GetActiveScene();
            if (string.IsNullOrEmpty(previous.path))
            {
                if (!Application.isBatchMode) Assert.Ignore("Save the open scene before running the scene-packing tests.");
                Assert.That(EditorSceneManager.SaveScene(previous, root + "/background.unity"), Is.True);
            }
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            Assert.That(EditorSceneManager.SaveScene(scene, root + "/active.unity"), Is.True);
            SceneManager.SetActiveScene(scene);
            yield return null;
            for (int i = 0; i < 600 && !MaterialTextureBatch.IsIdle; i++) yield return null;
            Assert.That(MaterialTextureBatch.IsIdle, Is.True, "Wait for fixture imports to finish before testing the scene packer.");
        }

        [TearDown]
        public void TearDown()
        {
            if (root == null) return;
            if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous);
            if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
            Undo.ClearAll();
            Assert.That(root, Does.StartWith("Assets/__LightbulbPackingTests_"));
            AssetDatabase.DeleteAsset(root);
            root = null;
        }

        private static bool HasChannelApi => AppDomain.CurrentDomain.GetAssemblies()
            .Any(a => a.GetType("Mochie.TexturePacker+Channel") != null);

        private Texture2D Texture(Color? color = null, bool srgb = false)
        {
            var image = new Texture2D(16, 16, TextureFormat.RGBA32, false, true);
            image.SetPixels(Enumerable.Repeat(color ?? new Color(0.4f, 0.4f, 0.4f), 256).ToArray());
            image.Apply();
            string path = AssetDatabase.GenerateUniqueAssetPath(root + "/source.png");
            File.WriteAllBytes(path, image.EncodeToPNG());
            Object.DestroyImmediate(image);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.sRGBTexture = srgb;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        private Material Material(string shaderName = "Mochie/Standard")
        {
            var shader = Shader.Find(shaderName);
            if (shader == null) Assert.Ignore(shaderName + " is not installed.");
            var material = new Material(shader);
            AssetDatabase.CreateAsset(material, AssetDatabase.GenerateUniqueAssetPath(root + "/material.mat"));
            new GameObject("Renderer").AddComponent<MeshRenderer>().sharedMaterial = material;
            return material;
        }

        private Material MobileMaterial()
        {
            Material material = Material(MobileShaderName);
            if (!material.HasProperty("_SpecTint"))
                Assert.Ignore("Install the Mochie 2.0 Standard Mobile shader.");
            return material;
        }

        private static Color RawPixel(string path)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try { Assert.That(ImageConversion.LoadImage(texture, File.ReadAllBytes(path)), Is.True); return texture.GetPixel(5, 5); }
            finally { Object.DestroyImmediate(texture); }
        }

        [TestCase("Mochie/Standard", false, 0)]
        [TestCase("Mochie/Standard", false, 1)]
        [TestCase("Mochie/Standard", false, 2)]
        [TestCase("Mochie/Standard Lite", false, 0)]
        [TestCase("Mochie/Standard Lite", false, 1)]
        [TestCase("Mochie/Standard Lite", false, 2)]
        [TestCase("Mochie/Standard", true, 0)]
        [TestCase("Mochie/Standard", true, 1)]
        [TestCase("Mochie/Standard", true, 2)]
        public void ZeroOrOneDistinctSourceIsSkippedWithoutMutation(string shaderName, bool detail, int slots)
        {
            Material material = Material(shaderName);
            string prefix = detail ? "_Detail" : "_";
            Texture2D source = slots > 0 ? Texture() : null;
            if (slots > 0) material.SetTexture(prefix + "RoughnessMap", source);
            if (slots > 1) material.SetTexture(prefix + "MetallicMap", source);
            string before = EditorJsonUtility.ToJson(material);
            string[] files = Directory.GetFiles(root, "*.png");
            var preview = MochieScenePacker.Collect(scene, true);
            Assert.That(preview.Entries, Is.Empty);
            if (slots > 0) Assert.That(preview.Notes.Any(n => n.Contains("only one distinct source texture")), Is.True);
            var result = MochieScenePacker.Apply(preview, new MochieScenePacker.Adapter());
            Assert.That(result.Changed, Is.Zero);
            Assert.That(result.Outputs, Is.Empty);
            Assert.That(EditorJsonUtility.ToJson(material), Is.EqualTo(before));
            Assert.That(Directory.GetFiles(root, "*.png"), Is.EquivalentTo(files));
        }

        [Test]
        public void OnePrimaryAndOneDetailSourceDoNotCombineIntoEligibility()
        {
            Material material = Material();
            material.SetTexture("_RoughnessMap", Texture());
            material.SetTexture("_DetailRoughnessMap", Texture());
            var preview = MochieScenePacker.Collect(scene, true);
            Assert.That(preview.Entries, Is.Empty);
            Assert.That(preview.Notes.Count(n => n.Contains("only one distinct source texture")), Is.EqualTo(2));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PacksOnlyGroupWithTwoDistinctSourcesAndPreservesSingleSourceGroup(bool detail)
        {
            Material material = Material();
            string eligible = detail ? "_Detail" : "_";
            string skipped = detail ? "_" : "_Detail";
            material.SetTexture(eligible + "RoughnessMap", Texture());
            material.SetTexture(eligible + "MetallicMap", Texture());
            Texture2D single = Texture();
            material.SetTexture(skipped + "RoughnessMap", single);
            material.SetFloat(skipped + "RoughnessStrength", .37f);
            var preview = MochieScenePacker.Collect(scene, true);
            Assert.That(preview.Entries.Single().Primary, Is.EqualTo(!detail));
            Assert.That(preview.Entries.Single().Detail, Is.EqualTo(detail));
            var result = MochieScenePacker.Apply(preview, new MochieScenePacker.Adapter());
            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.Outputs.Count, Is.EqualTo(1));
            Assert.That(result.ClearedReferences, Is.EqualTo(2));
            Assert.That(material.GetTexture(skipped + "RoughnessMap"), Is.EqualTo(single));
            Assert.That(material.GetFloat(skipped + "RoughnessStrength"), Is.EqualTo(.37f));
            Assert.That(material.GetFloat(detail ? "_PrimaryWorkflow" : "_DetailWorkflow"), Is.Zero);
            Assert.That(material.GetTexture(skipped + "PackedMap"), Is.Null);
        }

        [TestCase("Mochie/Standard")]
        [TestCase("Mochie/Standard Lite")]
        public void NativePackerWritesChannelsSwitchesWorkflowAndUndoRestoresMaterial(string shaderName)
        {
            var adapter = new MochieScenePacker.Adapter();
            Material material = Material(shaderName);
            Texture2D source = Texture();
            foreach (string channel in new[] { "Occlusion", "Roughness", "Metallic", "Height" }) material.SetTexture("_" + channel + "Map", source);
            Texture2D height = Texture();
            material.SetTexture("_HeightMap", height);
            material.SetFloat("_OcclusionStrength", 0.3f);
            material.SetFloat("_RoughnessStrength", 0.4f);
            material.SetFloat("_MetallicStrength", 0.5f);
            material.SetFloat("_HeightStrength", 0.05f);
            // A second renderer shares the material, but only one output should be created.
            new GameObject("Duplicate use").AddComponent<MeshRenderer>().sharedMaterial = material;
            var preview = MochieScenePacker.Collect(scene, true);
            Assert.That(preview.Entries.Count, Is.EqualTo(1));
            byte[] original = File.ReadAllBytes(AssetDatabase.GetAssetPath(source));
            var result = MochieScenePacker.Apply(preview, adapter);
            Assert.That(result.Errors, Is.Empty, string.Join("\n", result.Errors));
            Assert.That(result.Changed, Is.EqualTo(1));
            Assert.That(result.Outputs.Count, Is.EqualTo(1));
            Color packed = RawPixel(result.Outputs.Single());
            Assert.That(packed.r, Is.EqualTo(0.40f).Within(0.01f));
            Assert.That(packed.g, Is.EqualTo(0.40f).Within(0.01f));
            Assert.That(packed.b, Is.EqualTo(0.40f).Within(0.01f));
            Assert.That(material.GetFloat("_PackedOcclusionStrength"), Is.EqualTo(0.3f));
            Assert.That(material.GetFloat("_PackedRoughnessStrength"), Is.EqualTo(0.4f));
            Assert.That(material.GetFloat("_PackedMetallicStrength"), Is.EqualTo(0.5f));
            // Same scalar results as Mochie's separate shader paths, with strengths applied once.
            Assert.That(Mathf.Lerp(1, packed.r, material.GetFloat("_PackedOcclusionStrength")), Is.EqualTo(.82f).Within(.01f));
            Assert.That(packed.g * material.GetFloat("_PackedRoughnessStrength"), Is.EqualTo(.16f).Within(.01f));
            Assert.That(packed.b * material.GetFloat("_PackedMetallicStrength"), Is.EqualTo(.20f).Within(.01f));
            Assert.That(packed.a, Is.EqualTo(0.40f).Within(0.01f), "Height strength must not be baked a second time");
            Assert.That(material.GetFloat("_HeightStrength"), Is.EqualTo(0.05f));
            Assert.That(material.GetFloat("_PrimaryWorkflow"), Is.EqualTo(1));
            Assert.That(material.IsKeywordEnabled("_WORKFLOW_PACKED_ON"), Is.True);
            Assert.That(material.GetTexture("_NormalMap"), Is.Null);
            foreach (string channel in new[] { "Occlusion", "Roughness", "Metallic", "Height" })
                Assert.That(material.GetTexture("_" + channel + "Map"), Is.Null);
            Assert.That(result.ClearedReferences, Is.EqualTo(4));
            Assert.That(material.GetFloat("_PackedHeight"), Is.EqualTo(1));
            Assert.That(material.IsKeywordEnabled("_PARALLAX_ON"), Is.True);
            Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(source)), Is.EqualTo(original));
            Assert.That(MochieScenePacker.Collect(scene, true).Entries, Is.Empty);
            Undo.PerformUndo();
            Assert.That(material.GetFloat("_PrimaryWorkflow"), Is.Zero);
            Assert.That(material.GetTexture("_PackedMap"), Is.Null);
            foreach (string channel in new[] { "Occlusion", "Roughness", "Metallic", "Height" })
                Assert.That(material.GetTexture("_" + channel + "Map"), Is.EqualTo(channel == "Height" ? height : source));
            Assert.That(File.Exists(result.Outputs.Single()), Is.True);
        }

        [Test]
        public void DetailPackingPreservesBlendStrengthAndDisablesAbsentChannels()
        {
            Material material = Material();
            material.SetTexture("_DetailRoughnessMap", Texture());
            material.SetTexture("_DetailOcclusionMap", Texture());
            material.SetFloat("_DetailRoughnessStrength", 0.3f);
            Assert.That(MochieScenePacker.Collect(scene, false).Entries, Is.Empty);
            var preview = MochieScenePacker.Collect(scene, true);
            Assert.That(preview.Entries.Single().Primary, Is.False);
            var result = MochieScenePacker.Apply(preview, new MochieScenePacker.Adapter());
            Assert.That(result.Errors, Is.Empty, string.Join("\n", result.Errors));
            Assert.That(RawPixel(result.Outputs.Single()).g, Is.EqualTo(0.4f).Within(0.01f));
            Assert.That(material.GetFloat("_DetailRoughnessStrength"), Is.EqualTo(0.3f));
            Assert.That(material.GetFloat("_DetailOcclusionStrength"), Is.EqualTo(1));
            Assert.That(material.GetFloat("_DetailMetallicStrength"), Is.Zero);
            Assert.That(material.GetFloat("_DetailWorkflow"), Is.EqualTo(1));
            Assert.That(material.IsKeywordEnabled("_WORKFLOW_DETAIL_PACKED_ON"), Is.True);
            Assert.That(material.GetTexture("_DetailRoughnessMap"), Is.Null);
            Assert.That(result.ClearedReferences, Is.EqualTo(2));
        }

        [Test]
        public void StaleMaterialAndSceneChangesRefuseBeforeWritingAndCancellationLeavesMaterialSeparate()
        {
            Material material = Material();
            material.SetTexture("_MetallicMap", Texture());
            material.SetTexture("_RoughnessMap", Texture());
            var adapter = new MochieScenePacker.Adapter();
            var preview = MochieScenePacker.Collect(scene, true);
            material.SetFloat("_MetallicStrength", 0.37f);
            Assert.Throws<InvalidOperationException>(() => MochieScenePacker.Apply(preview, adapter));
            preview = MochieScenePacker.Collect(scene, true);
            SceneManager.SetActiveScene(previous);
            Assert.Throws<InvalidOperationException>(() => MochieScenePacker.Apply(preview, adapter));
            SceneManager.SetActiveScene(scene);
            Assert.That(MochieScenePacker.Apply(preview, adapter, _ => true).Cancelled, Is.True);
            Assert.That(material.GetFloat("_PrimaryWorkflow"), Is.Zero);
            Assert.That(Directory.GetFiles(root, "*.png").Length, Is.EqualTo(2));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MatchingInputsShareOneOutputAndPreserveIndependentAreaLitAndRuntimeStrengths(bool detail)
        {
            Material a = Material();
            var lite = Shader.Find("Mochie/Standard Lite");
            Material b = detail ? Material() : lite != null ? Material(lite.name) : MobileMaterial();
            string prefix = detail ? "_Detail" : "_";
            Texture2D source = Texture();
            Texture2D occlusion = Texture();
            foreach (Material material in new[] { a, b })
            {
                material.SetTexture(prefix + "RoughnessMap", source);
                material.SetTexture(prefix + "OcclusionMap", occlusion);
                material.SetTextureScale(prefix + "PackedMap", new Vector2(3, 4));
                material.SetTextureOffset(prefix + "PackedMap", new Vector2(0.2f, 0.3f));
            }
            a.SetTextureOffset("_AreaLitOcclusion", new Vector2(0.1f, 0.2f));
            b.SetTextureOffset("_AreaLitOcclusion", new Vector2(0.7f, 0.8f));
            a.SetTextureScale("_AreaLitOcclusion", new Vector2(0.25f, 0.25f));
            b.SetTextureScale("_AreaLitOcclusion", new Vector2(0.5f, 0.5f));
            string strength = detail ? "_DetailRoughnessStrength" : "_HeightStrength";
            a.SetFloat(strength, 0.1f);
            b.SetFloat(strength, 0.8f);
            if (!detail)
                foreach (string channel in new[] { "Metallic", "Roughness", "Occlusion" })
                {
                    a.SetFloat("_" + channel + "Strength", 0);
                    b.SetFloat("_" + channel + "Strength", 1);
                }
            string beforeA = EditorJsonUtility.ToJson(a);
            string beforeB = EditorJsonUtility.ToJson(b);
            var result = MochieScenePacker.Apply(MochieScenePacker.Collect(scene, true), new MochieScenePacker.Adapter());
            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.Changed, Is.EqualTo(2));
            Assert.That(result.Outputs.Count, Is.EqualTo(1));
            Assert.That(result.Reused, Is.EqualTo(1));
            Assert.That(result.ClearedReferences, Is.EqualTo(4));
            Assert.That(a.GetTexture(prefix + "RoughnessMap"), Is.Null);
            Assert.That(b.GetTexture(prefix + "RoughnessMap"), Is.Null);
            Assert.That(a.GetTexture(prefix + "PackedMap"), Is.SameAs(b.GetTexture(prefix + "PackedMap")));
            Assert.That(b.GetTextureScale(prefix + "PackedMap"), Is.EqualTo(Vector2.one));
            Assert.That(b.GetTextureOffset(prefix + "PackedMap"), Is.EqualTo(Vector2.zero));
            Assert.That(a.GetTextureOffset("_AreaLitOcclusion"), Is.EqualTo(new Vector2(0.1f, 0.2f)));
            Assert.That(b.GetTextureOffset("_AreaLitOcclusion"), Is.EqualTo(new Vector2(0.7f, 0.8f)));
            Assert.That(b.GetTextureScale("_AreaLitOcclusion"), Is.EqualTo(new Vector2(0.5f, 0.5f)));
            Assert.That(a.GetFloat(strength), Is.EqualTo(0.1f));
            Assert.That(b.GetFloat(strength), Is.EqualTo(0.8f));
            if (!detail)
            {
                foreach (string channel in new[] { "Metallic", "Roughness", "Occlusion" })
                {
                    Assert.That(a.GetFloat("_Packed" + channel + "Strength"), Is.Zero);
                    Assert.That(b.GetFloat("_Packed" + channel + "Strength"), Is.EqualTo(1));
                }
                Assert.That(RawPixel(result.Outputs.Single()).g, Is.EqualTo(.4f).Within(.01f), "Zero strength must retain source detail");
                a.SetFloat("_PackedRoughnessStrength", 1);
                Assert.That(a.GetTexture("_PackedMap"), Is.SameAs(b.GetTexture("_PackedMap")));
                Assert.That(RawPixel(result.Outputs.Single()).g, Is.EqualTo(.4f).Within(.01f));
            }
            Assert.That(b.IsKeywordEnabled(detail ? "_WORKFLOW_DETAIL_PACKED_ON" : "_WORKFLOW_PACKED_ON"), Is.True);
            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(a), Is.EqualTo(beforeA));
            Assert.That(EditorJsonUtility.ToJson(b), Is.EqualTo(beforeB));
            Assert.That(File.Exists(result.Outputs.Single()), Is.True);
        }

        [Test]
        public void PrimaryUsesNativeSourceComponentAndRepackingProtectsSharedPng()
        {
            var a = Material();
            var b = Material();
            var ao = Texture(new Color(.2f, .7f, .4f));
            var roughness = Texture();
            foreach (var mat in new[] { a, b })
            {
                mat.SetTexture("_OcclusionMap", ao);
                mat.SetTexture("_RoughnessMap", roughness);
            }
            var adapter = new MochieScenePacker.Adapter();
            var first = MochieScenePacker.Apply(MochieScenePacker.Collect(scene, false), adapter);
            Assert.That(first.Errors, Is.Empty);
            string shared = first.Outputs.Single();
            Assert.That(RawPixel(shared).r, Is.EqualTo(HasChannelApi ? .7f : .2f).Within(.01f));
            var original = File.ReadAllBytes(shared);
            a.SetFloat("_PrimaryWorkflow", 0);
            a.SetTexture("_OcclusionMap", roughness);
            a.SetTexture("_RoughnessMap", ao);
            var second = MochieScenePacker.Apply(MochieScenePacker.Collect(scene, false), adapter);
            Assert.That(second.Errors, Is.Empty);
            Assert.That(second.Outputs.Single(), Is.Not.EqualTo(shared));
            Assert.That(AssetDatabase.GetAssetPath(b.GetTexture("_PackedMap")), Is.EqualTo(shared));
            Assert.That(File.ReadAllBytes(shared), Is.EqualTo(original));
        }

        [Test]
        public void DetailAlphaFollowsInstalledApiAndOutputSharingRespectsBlendModes()
        {
            var a = Material();
            var b = Material();
            var ao = Texture(new Color(.3f, .7f, .4f, .2f));
            var roughness = Texture(new Color(.6f, .1f, .4f, .8f));
            foreach (var mat in new[] { a, b })
            {
                mat.SetTexture("_DetailOcclusionMap", ao);
                mat.SetTexture("_DetailRoughnessMap", roughness);
                mat.SetInt("_DetailMaskMode", 0);
                mat.SetInt("_DetailMetallicBlend", 0);
            }
            a.SetInt("_DetailOcclusionBlend", 1);
            a.SetInt("_DetailRoughnessBlend", 2);
            b.SetInt("_DetailOcclusionBlend", 2);
            b.SetInt("_DetailRoughnessBlend", 1);
            var result = MochieScenePacker.Apply(MochieScenePacker.Collect(scene, true), new MochieScenePacker.Adapter());
            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.Outputs.Count, Is.EqualTo(HasChannelApi ? 2 : 1));
            Color pixelA = RawPixel(AssetDatabase.GetAssetPath(a.GetTexture("_DetailPackedMap")));
            Assert.That(pixelA.r, Is.EqualTo(.3f).Within(.01f));
            Assert.That(pixelA.g, Is.EqualTo(.6f).Within(.01f));
            if (HasChannelApi)
            {
                Assert.That(pixelA.a, Is.EqualTo(.2f).Within(.01f));
                Assert.That(pixelA.b, Is.Zero.Within(.01f));
                Assert.That(RawPixel(AssetDatabase.GetAssetPath(b.GetTexture("_DetailPackedMap"))).a, Is.EqualTo(.8f).Within(.01f));
            }
        }

        [TestCase("offset")]
        [TestCase("scale")]
        [TestCase("source")]
        [TestCase("height")]
        public void OutputSharingFollowsTheInstalledPackersSamplingInputs(string difference)
        {
            Material a = Material();
            Material b = Material();
            var source = Texture();
            a.SetTexture("_RoughnessMap", source);
            b.SetTexture("_RoughnessMap", source);
            var metallic = Texture();
            a.SetTexture("_MetallicMap", metallic);
            b.SetTexture("_MetallicMap", metallic);
            if (difference == "offset") b.SetTextureOffset("_RoughnessMap", new Vector2(0.2f, 0.3f));
            if (difference == "scale") b.SetTextureScale("_RoughnessMap", new Vector2(2, 3));
            if (difference == "source") b.SetTexture("_RoughnessMap", Texture());
            if (difference == "height") b.SetTexture("_HeightMap", source);
            var result = MochieScenePacker.Apply(MochieScenePacker.Collect(scene, true), new MochieScenePacker.Adapter());
            Assert.That(result.Errors, Is.Empty);
            bool shared = HasChannelApi && (difference == "offset" || difference == "scale");
            Assert.That(result.Outputs.Count, Is.EqualTo(shared ? 1 : 2));
            Assert.That(result.Reused, Is.EqualTo(shared ? 1 : 0));
            Assert.That(a.GetTexture("_PackedMap") == b.GetTexture("_PackedMap"), Is.EqualTo(shared));
        }

        [TestCase("Mochie/Standard", "Metallic", 2)]
        [TestCase("Mochie/Standard", "Roughness", 1)]
        [TestCase("Mochie/Standard", "Occlusion", 0)]
        [TestCase("Mochie/Standard Lite", "Metallic", 2)]
        [TestCase("Mochie/Standard Lite", "Roughness", 1)]
        [TestCase("Mochie/Standard Lite", "Occlusion", 0)]
        public void MissingPrimaryMapsKeepNeutralChannelAndOriginalSlider(string shaderName, string missing, int channelIndex)
        {
            Material material = Material(shaderName);
            foreach (string channel in new[] { "Metallic", "Roughness", "Occlusion" })
            {
                if (channel != missing) material.SetTexture("_" + channel + "Map", Texture());
                material.SetFloat("_" + channel + "Strength", .37f);
            }
            var result = MochieScenePacker.Apply(MochieScenePacker.Collect(scene, false), new MochieScenePacker.Adapter());
            Assert.That(result.Errors, Is.Empty);
            Assert.That(RawPixel(result.Outputs.Single())[channelIndex], Is.EqualTo(1).Within(.01f));
            foreach (string channel in new[] { "Metallic", "Roughness", "Occlusion" })
                Assert.That(material.GetFloat("_Packed" + channel + "Strength"), Is.EqualTo(.37f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MobilePacksOrCleansPrimaryRgbAndRetainsHeightAndDetail(bool alreadyPacked)
        {
            Material material = MobileMaterial();
            var source = new Color(.18f, .42f, .76f, .23f);
            var occlusion = Texture(source);
            var roughness = Texture(new Color(.13f, .65f, .27f, .9f));
            var metallic = Texture(new Color(.32f, .83f, .37f, .8f));
            var height = Texture();
            var detailMaps = new[] { "_DetailOcclusionMap", "_DetailRoughnessMap", "_DetailMetallicMap", "_DetailPackedMap" };
            foreach (string property in detailMaps) material.SetTexture(property, height);
            material.SetInt("_DetailWorkflow", 1);
            material.SetTexture("_HeightMap", height);
            material.SetInt("_PackedHeight", 1);
            material.SetInt("_HeightChannel", 0);
            material.SetTexture("_OcclusionMap", occlusion);
            Assert.That(MochieScenePacker.Collect(scene, true).Entries, Is.Empty, "Height does not add an eligible primary source.");
            material.SetTexture("_RoughnessMap", roughness);
            material.SetTexture("_MetallicMap", metallic);
            if (alreadyPacked)
            {
                material.SetTexture("_PackedMap", occlusion);
                material.SetInt("_PrimaryWorkflow", 1);
                material.EnableKeyword("_WORKFLOW_PACKED_ON");
            }

            string before = EditorJsonUtility.ToJson(material);
            var preview = MochieScenePacker.Collect(scene, true);
            var entry = preview.Entries.Single();
            Assert.That(entry.Primary, Is.EqualTo(!alreadyPacked));
            Assert.That(entry.CleanupPrimary, Is.EqualTo(alreadyPacked));
            Assert.That(entry.Detail || entry.CleanupDetail, Is.False);
            var result = MochieScenePacker.Apply(preview, new MochieScenePacker.Adapter());
            Assert.That(result.Errors, Is.Empty);
            if (alreadyPacked)
            {
                Assert.That(result.Outputs, Is.Empty);
                Assert.That(material.GetTexture("_PackedMap"), Is.SameAs(occlusion));
            }
            else
            {
                string output = result.Outputs.Single();
                Color packed = RawPixel(output);
                Assert.That(packed.r, Is.EqualTo(.42f).Within(.01f));
                Assert.That(packed.g, Is.EqualTo(.65f).Within(.01f));
                Assert.That(packed.b, Is.EqualTo(.83f).Within(.01f));
                Assert.That(packed.a, Is.EqualTo(1).Within(.01f));
                Assert.That(((TextureImporter)AssetImporter.GetAtPath(output)).alphaSource, Is.EqualTo(TextureImporterAlphaSource.None));
            }
            Assert.That(result.ClearedReferences, Is.EqualTo(3));
            Assert.That(material.GetInt("_PrimaryWorkflow"), Is.EqualTo(1));
            Assert.That(material.IsKeywordEnabled("_WORKFLOW_PACKED_ON"), Is.True);
            Assert.That(material.GetTexture("_HeightMap"), Is.SameAs(height));
            Assert.That(material.GetInt("_PackedHeight"), Is.EqualTo(1));
            Assert.That(material.GetInt("_HeightChannel"), Is.Zero);
            Assert.That(material.GetInt("_DetailWorkflow"), Is.EqualTo(1));
            foreach (string property in detailMaps) Assert.That(material.GetTexture(property), Is.SameAs(height));
            Assert.That(MochieScenePacker.Collect(scene, true).Entries, Is.Empty);
            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(material), Is.EqualTo(before));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LinearFixFollowsMobilePrimaryWarningSlots(bool packed)
        {
            Material material = MobileMaterial();
            Texture2D active = Texture(srgb: true);
            Texture2D ignored = Texture(srgb: true);
            material.SetTexture("_PackedMap", packed ? active : ignored);
            material.SetTexture("_MetallicMap", packed ? ignored : active);
            material.SetTexture("_HeightMap", ignored);
            material.SetTexture("_DetailRoughnessMap", ignored);
            material.SetInt("_PrimaryWorkflow", packed ? 1 : 0);

            var candidate = FixMochieLinearTextures.Collect(scene).Single();
            Assert.That(candidate.Texture, Is.SameAs(active));
            Assert.That(candidate.Uses.Single(), Does.EndWith(packed ? "_PackedMap" : "_MetallicMap"));
        }

        [TestCase("Mochie/Standard", false, false)]
        [TestCase("Mochie/Standard", true, true)]
        [TestCase(MobileShaderName, false, false)]
        [TestCase(MobileShaderName, true, false)]
        public void SpecularWorkflowWarnsForItsDataMapsAndKeepsPrimaryWorkflow(string shaderName, bool specularAlpha, bool triplanar)
        {
            Material material = shaderName == MobileShaderName ? MobileMaterial() : Material(shaderName);
            if (!material.HasProperty("_SmoothnessSource")) Assert.Ignore("The installed shader has no Specular workflow.");
            material.SetInt("_PrimaryWorkflow", 2);
            material.SetInt("_SmoothnessSource", specularAlpha ? 1 : 0);
            material.SetInt("_PrimarySampleMode", triplanar ? 3 : 0);
            material.SetTexture("_RoughnessMap", Texture(srgb: true));
            material.SetTexture("_OcclusionMap", Texture(srgb: true));
            material.SetTexture("_HeightMap", Texture(srgb: true));
            material.SetTexture("_SpecGlossMap", Texture(srgb: true));
            material.SetTexture("_PackedMap", Texture(srgb: true));
            material.SetTexture("_DetailMetallicMap", Texture(srgb: true));
            material.SetTexture("_MetallicMap", Texture(srgb: true));

            var candidates = FixMochieLinearTextures.Collect(scene).Select(x => x.Texture).ToArray();
            var expected = new List<Texture> { material.GetTexture("_OcclusionMap") };
            if (!specularAlpha) expected.Add(material.GetTexture("_RoughnessMap"));
            if (shaderName != MobileShaderName && !triplanar) expected.Add(material.GetTexture("_HeightMap"));
            if (shaderName != MobileShaderName && !material.HasProperty("_SpecTint"))
                expected.Add(material.GetTexture("_DetailMetallicMap"));
            Assert.That(candidates, Is.EquivalentTo(expected));
            Assert.That(MochieScenePacker.Collect(scene, true).Entries, Is.Empty);
            Assert.That(material.GetInt("_PrimaryWorkflow"), Is.EqualTo(2));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RewriteSpecularDetailPackingKeepsMetallicReferenceAndPreservesWetnessInput(bool wetness)
        {
            Material material = Material();
            if (!material.HasProperty("_SpecTint")) Assert.Ignore("Install the Mochie 2.0 Standard shader.");
            material.SetInt("_PrimaryWorkflow", 2);
            material.EnableKeyword("_WORKFLOW_SPECULAR_ON");
            var metallic = Texture(new Color(.65f, .37f, .82f));
            material.SetTexture("_DetailMetallicMap", metallic);
            material.SetFloat("_DetailMetallicStrength", .31f);
            material.SetTexture("_DetailRoughnessMap", Texture());
            if (wetness)
            {
                material.SetInt("_WetnessToggle", 1);
                material.SetTexture("_WetnessMap", Texture());
            }
            else
            {
                Assert.That(MochieScenePacker.Collect(scene, true).Entries, Is.Empty);
                material.SetTexture("_DetailOcclusionMap", Texture());
            }

            var preview = MochieScenePacker.Collect(scene, true);
            var entry = preview.Entries.Single();
            Assert.That(entry.Primary, Is.False);
            Assert.That(entry.Detail, Is.True);
            var result = MochieScenePacker.Apply(preview, new MochieScenePacker.Adapter());
            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.ClearedReferences, Is.EqualTo(wetness ? 1 : 2));
            Assert.That(RawPixel(result.Outputs.Single()).b, Is.EqualTo(.65f).Within(.01f));
            Assert.That(material.GetTexture("_DetailMetallicMap"), Is.SameAs(metallic));
            Assert.That(material.GetFloat("_DetailMetallicStrength"), Is.EqualTo(.31f));
            Assert.That(material.GetInt("_PrimaryWorkflow"), Is.EqualTo(2));
            Assert.That(material.IsKeywordEnabled("_WORKFLOW_SPECULAR_ON"), Is.True);
            Assert.That(MochieScenePacker.Collect(scene, true).Entries, Is.Empty);
        }

        private Material Packed(Texture2D texture, bool detail = false)
        {
            Material material = Material();
            material.SetTexture(detail ? "_DetailPackedMap" : "_PackedMap", texture);
            material.SetFloat(detail ? "_DetailWorkflow" : "_PrimaryWorkflow", 1);
            return material;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ExistingPackedCleanupPreservesSettingsFilesAndUndoWithoutRepacking(bool detail)
        {
            Texture2D source = Texture();
            Material material = Packed(source, detail);
            material.EnableKeyword(detail ? "_WORKFLOW_DETAIL_PACKED_ON" : "_WORKFLOW_PACKED_ON");
            string prefix = detail ? "_Detail" : "_";
            string[] channels = detail ? new[] { "Occlusion", "Roughness", "Metallic" } : new[] { "Occlusion", "Roughness", "Metallic", "Height" };
            foreach (string channel in channels) material.SetTexture(prefix + channel + "Map", source);
            material.SetTexture("_AreaLitOcclusion", source);
            material.SetTextureOffset("_AreaLitOcclusion", new Vector2(0.7f, 0.8f));
            material.SetTexture("_NormalMap", source);
            material.SetTexture("_DetailNormalMap", source);
            material.SetTexture("_HeightMask", source);
            material.SetTexture("_MainTex", source);
            material.SetTextureScale(prefix + "PackedMap", new Vector2(2, 3));
            material.SetTextureOffset(prefix + "PackedMap", new Vector2(0.2f, 0.4f));
            material.SetFloat(prefix + "MetallicChannel", 1);
            material.SetFloat("_PackedHeight", 1);
            material.SetFloat("_HeightStrength", 0.05f);
            material.SetFloat("_DetailRoughnessStrength", 0.37f);
            material.SetFloat("_PackedMetallicStrength", .23f);
            material.SetFloat("_PackedRoughnessStrength", .46f);
            material.SetFloat("_PackedOcclusionStrength", .69f);
            string before = EditorJsonUtility.ToJson(material);
            byte[] original = File.ReadAllBytes(AssetDatabase.GetAssetPath(source));
            var preview = MochieScenePacker.Collect(scene, true);
            var entry = preview.Entries.Single();
            Assert.That(entry.Primary || entry.Detail, Is.False);
            Assert.That(detail ? entry.CleanupDetail : entry.CleanupPrimary, Is.True);
            var result = MochieScenePacker.Apply(preview, new MochieScenePacker.Adapter());
            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.Changed, Is.EqualTo(1));
            Assert.That(result.ClearedReferences, Is.EqualTo(channels.Length));
            Assert.That(result.Outputs, Is.Empty);
            foreach (string channel in channels) Assert.That(material.GetTexture(prefix + channel + "Map"), Is.Null);
            Assert.That(material.GetTexture(prefix + "PackedMap"), Is.EqualTo(source));
            Assert.That(material.GetTextureScale(prefix + "PackedMap"), Is.EqualTo(new Vector2(2, 3)));
            Assert.That(material.GetTextureOffset(prefix + "PackedMap"), Is.EqualTo(new Vector2(0.2f, 0.4f)));
            Assert.That(material.GetFloat(prefix + "MetallicChannel"), Is.EqualTo(1));
            Assert.That(material.GetFloat("_PackedHeight"), Is.EqualTo(1));
            Assert.That(material.GetFloat("_HeightStrength"), Is.EqualTo(0.05f));
            Assert.That(material.GetFloat("_DetailRoughnessStrength"), Is.EqualTo(0.37f));
            Assert.That(material.GetFloat("_PackedMetallicStrength"), Is.EqualTo(.23f));
            Assert.That(material.GetFloat("_PackedRoughnessStrength"), Is.EqualTo(.46f));
            Assert.That(material.GetFloat("_PackedOcclusionStrength"), Is.EqualTo(.69f));
            Assert.That(material.GetTextureOffset("_AreaLitOcclusion"), Is.EqualTo(new Vector2(0.7f, 0.8f)));
            foreach (string property in new[] { "_AreaLitOcclusion", "_NormalMap", "_DetailNormalMap", "_HeightMask", "_MainTex" })
                Assert.That(material.GetTexture(property), Is.EqualTo(source));
            Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(source)), Is.EqualTo(original));
            Assert.That(MochieScenePacker.Collect(scene, true).Entries, Is.Empty);
            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(material), Is.EqualTo(before));
        }

        [TestCase("missing_texture")]
        [TestCase("missing_keyword")]
        [TestCase("detail_excluded")]
        public void ExistingPackedCleanupRefusesUnsafeOrExcludedWorkflows(string condition)
        {
            bool detail = condition == "detail_excluded";
            Texture2D source = Texture();
            Material material = Packed(source, detail);
            string prefix = detail ? "_Detail" : "_";
            material.SetTexture(prefix + "RoughnessMap", source);
            if (condition != "missing_keyword") material.EnableKeyword(detail ? "_WORKFLOW_DETAIL_PACKED_ON" : "_WORKFLOW_PACKED_ON");
            if (condition == "missing_texture") material.SetTexture(prefix + "PackedMap", null);
            var preview = MochieScenePacker.Collect(scene, !detail);
            Assert.That(preview.Entries, Is.Empty);
            Assert.That(material.GetTexture(prefix + "RoughnessMap"), Is.EqualTo(source));
        }

        [Test]
        public void ExistingPackedCleanupRejectsChangedPackedTextureAndHonorsCancellationAndExclusion()
        {
            Texture2D source = Texture();
            Material material = Packed(source);
            material.EnableKeyword("_WORKFLOW_PACKED_ON");
            material.SetTexture("_RoughnessMap", source);
            var adapter = new MochieScenePacker.Adapter();
            var preview = MochieScenePacker.Collect(scene, false);
            preview.Entries.Single().Included = false;
            Assert.That(MochieScenePacker.Apply(preview, adapter).Changed, Is.Zero);
            preview.Entries.Single().Included = true;
            Assert.That(MochieScenePacker.Apply(preview, adapter, _ => true).Cancelled, Is.True);
            var importer = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(source));
            importer.filterMode = FilterMode.Point;
            importer.SaveAndReimport();
            Assert.Throws<InvalidOperationException>(() => MochieScenePacker.Apply(preview, adapter));
            Assert.That(material.GetTexture("_RoughnessMap"), Is.EqualTo(source));
        }

        [Test]
        public void FailureAfterPrimaryPackRestoresMaterialAndKeepsSourceReferences()
        {
            Material material = Material();
            Texture2D source = Texture();
            material.SetTexture("_RoughnessMap", source);
            material.SetTexture("_MetallicMap", Texture());
            string before = EditorJsonUtility.ToJson(material);
            var preview = MochieScenePacker.Collect(scene, false);
            // Force the second operation to fail eligibility after the real primary pack has written its PNG.
            preview.Entries.Single().Detail = true;
            var result = MochieScenePacker.Apply(preview, new MochieScenePacker.Adapter());
            Assert.That(result.Errors.Count, Is.EqualTo(1));
            Assert.That(result.Changed, Is.Zero);
            Assert.That(result.ClearedReferences, Is.Zero);
            Assert.That(result.Outputs.Count, Is.EqualTo(1));
            Assert.That(EditorJsonUtility.ToJson(material), Is.EqualTo(before));
            Assert.That(File.Exists(AssetDatabase.GetAssetPath(source)), Is.True);
        }
    }
}
