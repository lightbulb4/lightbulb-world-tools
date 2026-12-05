using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Lightbulb.WorldTools
{
    internal static class MochieScenePacker
    {
        internal sealed class Entry
        {
            internal Material Material;
            internal bool Primary;
            internal bool Detail;
            internal bool CleanupPrimary;
            internal bool CleanupDetail;
            internal bool Included = true;
            internal string State;
            internal readonly Dictionary<string, Hash128> Sources = new Dictionary<string, Hash128>();
        }

        internal sealed class Preview
        {
            internal Scene Scene;
            internal readonly List<Entry> Entries = new List<Entry>();
            internal readonly List<string> Notes = new List<string>();
        }

        internal sealed class Result
        {
            internal int Changed;
            internal int Reused;
            internal int ClearedReferences;
            internal bool Cancelled;
            internal readonly List<string> Outputs = new List<string>();
            internal readonly List<string> Errors = new List<string>();
        }

        private static readonly string[] DetailMaps = { "_DetailOcclusionMap", "_DetailRoughnessMap", "_DetailMetallicMap" };
        private static readonly string[] SpecularDetailMaps = { "_DetailOcclusionMap", "_DetailRoughnessMap" };
        private static readonly string[] PrimaryMaps = { "_OcclusionMap", "_RoughnessMap", "_MetallicMap", "_HeightMap" };
        private static readonly string[] MobilePrimaryMaps = { "_OcclusionMap", "_RoughnessMap", "_MetallicMap" };

        internal static bool Supports(Material material) => material != null && material.shader != null &&
            (material.shader.name == "Mochie/Standard" || material.shader.name == "Mochie/Standard Lite" ||
                (material.shader.name == "Mochie/Standard Mobile" && UsesRewriteSpecular(material) &&
                    material.shader.keywordSpace.FindKeyword("_WORKFLOW_PACKED_ON").isValid));

        internal static bool SupportsDetail(Material material) => material.shader.name == "Mochie/Standard";

        // Standard Mobile keeps properties for height and detail data maps, but its passes do not sample them.
        internal static bool SupportsPrimaryHeight(Material material) => material.shader.name != "Mochie/Standard Mobile";

        private static bool UsesRewriteSpecular(Material material) => material.HasProperty("_SpecTint") &&
            material.shader.keywordSpace.FindKeyword("_WORKFLOW_SPECULAR_ON").isValid;

        internal static bool ShowsDetailMetallic(Material material) =>
            material.GetFloat("_PrimaryWorkflow") != 2 || !UsesRewriteSpecular(material);

        private static string[] Maps(Material material, bool detail) => detail ? DetailMaps :
            SupportsPrimaryHeight(material) ? PrimaryMaps : MobilePrimaryMaps;

        private static string[] ClearableMaps(Material material, bool detail) =>
            detail && !ShowsDetailMetallic(material) ? SpecularDetailMaps : Maps(material, detail);

        internal static Preview Collect(Scene scene, bool includeDetail)
        {
            var preview = new Preview { Scene = scene };
            foreach (Material material in SceneMaterials.Collect(scene))
            {
                if (!Supports(material)) continue;
                string reason = EmptyMaterialMaps.CannotEdit(material);
                if (reason != null) { preview.Notes.Add(material.name + ": " + reason); continue; }
                try
                {
                    bool primary = Eligible(material, false, preview.Notes);
                    bool detail = includeDetail && Eligible(material, true, preview.Notes);
                    bool cleanupPrimary = CleanupEligible(material, false, preview.Notes);
                    bool cleanupDetail = includeDetail && CleanupEligible(material, true, preview.Notes);
                    if (!primary && !detail && !cleanupPrimary && !cleanupDetail)
                    { preview.Notes.Add(material.name + ": no eligible packing or cleanup actions"); continue; }
                    var entry = new Entry { Material = material, Primary = primary, Detail = detail,
                        CleanupPrimary = cleanupPrimary, CleanupDetail = cleanupDetail, State = EditorJsonUtility.ToJson(material) };
                    foreach (bool isDetail in new[] { false, true })
                    {
                        if (isDetail ? !detail : !primary) continue;
                        foreach (string property in Maps(material, isDetail))
                        {
                            Texture texture = material.GetTexture(property);
                            if (texture == null) continue;
                            string path = AssetDatabase.GetAssetPath(texture);
                            if (!(texture is Texture2D) || string.IsNullOrEmpty(path))
                                throw new InvalidOperationException(property + " requires an asset-backed Texture2D");
                            if (texture is Texture2D image && image.streamingMipmaps && image.loadedMipmapLevel != 0)
                                throw new InvalidOperationException(property + ": full-resolution streaming mip is not loaded");
                            entry.Sources[path] = AssetDatabase.GetAssetDependencyHash(path);
                        }
                    }
                    foreach (bool isDetail in new[] { false, true })
                    {
                        if (isDetail ? !cleanupDetail : !cleanupPrimary) continue;
                        string path = AssetDatabase.GetAssetPath(material.GetTexture(isDetail ? "_DetailPackedMap" : "_PackedMap"));
                        entry.Sources[path] = AssetDatabase.GetAssetDependencyHash(path);
                    }
                    preview.Entries.Add(entry);
                }
                catch (Exception ex) { preview.Notes.Add(material.name + ": " + ex.Message); }
            }
            return preview;
        }

        private static bool Eligible(Material material, bool detail, List<string> notes = null)
        {
            if (detail && !SupportsDetail(material)) return false;
            string[] maps = Maps(material, detail);
            string prefix = detail ? "_Detail" : "_";
            string workflow = detail ? "_DetailWorkflow" : "_PrimaryWorkflow";
            var required = maps.Concat(new[] { workflow, prefix + "PackedMap", prefix + "OcclusionStrength", prefix + "RoughnessStrength", prefix + "MetallicStrength",
                prefix + "OcclusionChannel", prefix + "RoughnessChannel", prefix + "MetallicChannel" });
            if (!detail)
            {
                required = required.Concat(new[] { "_PackedMetallicStrength", "_PackedRoughnessStrength", "_PackedOcclusionStrength" });
                if (SupportsPrimaryHeight(material))
                    required = required.Concat(new[] { "_HeightStrength", "_HeightChannel", "_PackedHeight" });
            }
            foreach (string property in required)
                if (!material.HasProperty(property)) throw new InvalidOperationException("Unsupported Mochie property layout: " + property);
            if (material.GetFloat(workflow) != 0) return false;
            // Multiple slots referencing one texture still consume only one source texture.
            // Primary and detail each produce their own output, so count them independently.
            // Specular only uses detail metallic indirectly when wetness is enabled.
            bool usesWetness = detail && material.HasProperty("_WetnessToggle") &&
                material.GetInt("_WetnessToggle") == 1 && material.GetTexture("_WetnessMap") != null;
            string[] activeMaps = usesWetness ? maps : ClearableMaps(material, detail);
            int sources = activeMaps.Select(material.GetTexture).Where(t => t != null).Distinct().Take(2).Count();
            if (sources == 1) notes?.Add(material.name + (detail ? ": detail" : ": primary") +
                " packing skipped: only one distinct source texture; at least two are required.");
            return sources >= 2;
        }

        private static bool CleanupEligible(Material material, bool detail, List<string> notes)
        {
            if (detail && !SupportsDetail(material)) return false;
            if (material.GetFloat(detail ? "_DetailWorkflow" : "_PrimaryWorkflow") != 1 ||
                !ClearableMaps(material, detail).Any(p => material.GetTexture(p) != null)) return false;
            try { RequirePacked(material, detail); return true; }
            catch (InvalidOperationException ex) { notes.Add(material.name + ": " + ex.Message); return false; }
        }

        private static void RequirePacked(Material material, bool detail)
        {
            string property = detail ? "_DetailPackedMap" : "_PackedMap";
            if ((detail && !SupportsDetail(material)) ||
                material.GetFloat(detail ? "_DetailWorkflow" : "_PrimaryWorkflow") != 1 ||
                !material.IsKeywordEnabled(detail ? "_WORKFLOW_DETAIL_PACKED_ON" : "_WORKFLOW_PACKED_ON") ||
                !(material.GetTexture(property) is Texture2D texture) || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(texture)))
                throw new InvalidOperationException(property + ": cleanup requires an assigned texture asset and an enabled packed workflow/keyword; references retained.");
        }

        private static int ClearSources(Material material, bool detail)
        {
            RequirePacked(material, detail);
            int count = 0;
            foreach (string property in ClearableMaps(material, detail))
            {
                if (material.GetTexture(property) == null) continue;
                material.SetTexture(property, null);
                count++;
            }
            return count;
        }

        internal static Result Apply(Preview preview, Adapter adapter, Func<string, bool> cancel = null)
        {
            SceneMaterials.RequireActive(preview.Scene);
            var selected = preview.Entries.Where(e => e.Included).ToList();
            var current = new HashSet<Material>(SceneMaterials.Collect(preview.Scene));
            // Validate the whole selection before creating output files or changing materials.
            foreach (Entry entry in selected)
            {
                if (entry.Material == null || !current.Contains(entry.Material) || EditorJsonUtility.ToJson(entry.Material) != entry.State)
                    throw new InvalidOperationException("Scene/material changed; scan again before packing.");
                string reason = EmptyMaterialMaps.CannotEdit(entry.Material);
                if (reason != null) throw new InvalidOperationException(entry.Material.name + ": " + reason);
                foreach (var source in entry.Sources)
                    if (AssetDatabase.GetAssetDependencyHash(source.Key) != source.Value)
                        throw new InvalidOperationException("Source texture changed; scan again: " + source.Key);
            }
            var result = new Result();
            // Only completed packs are shared, and only for this operation. No persistent cache to become stale.
            var outputs = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
            if (selected.Count == 0) return result;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Pack Mochie scene materials");
            Undo.RegisterCompleteObjectUndo(selected.Select(e => (Object)e.Material).ToArray(), "Pack Mochie scene materials");
            try
            {
                foreach (Entry entry in selected)
                {
                    if (cancel != null && cancel(entry.Material.name)) { result.Cancelled = true; break; }
                    SceneMaterials.RequireActive(preview.Scene);
                    try
                    {
                        if (entry.Primary) adapter.Pack(entry.Material, false, outputs, result);
                        if (entry.Detail) adapter.Pack(entry.Material, true, outputs, result);
                        // Both packing operations must succeed before discarding their material references.
                        // Configure has already captured height presence and absent detail-channel strengths.
                        // Existing packed workflows only lose references: never reconfigure their channels,
                        // strengths, UVs, keywords or AreaLit settings from the leftover source maps.
                        int cleared = 0;
                        if (entry.Primary || entry.CleanupPrimary) cleared += ClearSources(entry.Material, false);
                        if (entry.Detail || entry.CleanupDetail) cleared += ClearSources(entry.Material, true);
                        EditorUtility.SetDirty(entry.Material);
                        result.Changed++;
                        result.ClearedReferences += cleared;
                    }
                    catch (Exception ex)
                    {
                        EditorJsonUtility.FromJsonOverwrite(entry.State, entry.Material);
                        EditorUtility.SetDirty(entry.Material);
                        result.Errors.Add(entry.Material.name + ": " + ex.GetBaseException().Message);
                    }
                }
            }
            finally { Undo.CollapseUndoOperations(group); }
            return result;
        }

        // Optional adapter: no Mochie assembly reference, copied packer, or edits to the installed shader.
        internal sealed class Adapter
        {
            private readonly PackingApi api;
            private readonly MethodInfo keywords;
            private readonly MethodInfo blend;
            private readonly object editor;

            internal Adapter()
            {
                Type packer = FindType("Mochie.TexturePacker");
                Type editorType = FindType("Mochie.StandardEditor");
                api = ChannelPacking.TryBind(packer, editorType) ?? (PackingApi)PropertyPacking.TryBind(packer);
                if (api == null)
                    throw new InvalidOperationException("Unsupported Mochie texture packer. Expected the Channel or MaterialProperty packing API.");
                keywords = editorType.GetMethod("SetKeywords", BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(Material) }, null);
                blend = editorType.GetMethod("SetBlendMode", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Material) }, null);
                if (keywords == null || blend == null)
                    throw new InvalidOperationException("The installed Mochie Standard editor is missing SetKeywords or SetBlendMode.");
                editor = Activator.CreateInstance(editorType);
                Shader shader = Shader.Find(api.ShaderName);
                if (shader == null || !shader.isSupported || ShaderUtil.ShaderHasError(shader))
                    throw new InvalidOperationException($"Mochie shader {api.ShaderName} is missing or cannot run on this graphics device.");
            }

            private static Type FindType(string name)
            {
                var types = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, false)).Where(t => t != null).ToArray();
                if (types.Length != 1) throw new InvalidOperationException("Install one copy of Mochie Standard with its editor tools first (missing or duplicate " + name + ").");
                return types[0];
            }

            // Bind to the available signatures so point releases can use the same integration.
            private abstract class PackingApi
            {
                internal abstract string ShaderName { get; }
                internal abstract object[] Arguments(Material material, bool detail, BinaryWriter key);
                internal abstract Texture2D Bake(Material material, bool detail, object[] arguments);

                protected static MethodInfo Method(Type type, string name, params Type[] parameters) =>
                    type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, parameters, null);

                protected static void WriteTexture(BinaryWriter key, Texture texture)
                {
                    key.Write(texture != null);
                    if (texture == null) return;
                    if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture, out string guid, out long localId))
                        throw new InvalidOperationException("Source texture has no stable asset identity.");
                    key.Write(guid);
                    key.Write(localId);
                    key.Write(AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(texture)).ToString());
                }
            }

            private sealed class PropertyPacking : PackingApi
            {
                internal override string ShaderName => "Hidden/Mochie/TexturePacker";
                private readonly MethodInfo pack, scaleAndOffset;

                private PropertyPacking(MethodInfo pack, MethodInfo scaleAndOffset)
                { this.pack = pack; this.scaleAndOffset = scaleAndOffset; }

                internal static PropertyPacking TryBind(Type packer)
                {
                    var signature = new List<Type> { typeof(Material) };
                    for (int i = 0; i < 4; i++) { signature.Add(typeof(MaterialProperty)); signature.Add(typeof(float)); }
                    signature.Add(typeof(MaterialProperty));
                    var pack = Method(packer, "PackTextures", signature.ToArray());
                    var st = Method(packer, "GetTextureScaleAndOffset", typeof(Material), typeof(MaterialProperty), typeof(string));
                    return pack?.ReturnType == typeof(Texture2D) && st?.ReturnType == typeof(Vector4) ? new PropertyPacking(pack, st) : null;
                }

                internal override object[] Arguments(Material material, bool detail, BinaryWriter key)
                {
                    var properties = MaterialEditor.GetMaterialProperties(new Object[] { material }).ToDictionary(p => p.name);
                    var args = new List<object> { material };
                    string[] maps = Maps(material, detail);
                    foreach (string name in maps)
                    {
                        MaterialProperty property = properties[name];
                        args.Add(property);
                        args.Add(1f);
                        Vector4 st = (Vector4)scaleAndOffset.Invoke(null, new object[] { material, property, name });
                        for (int i = 0; i < 4; i++) key.Write(st[i]);
                        WriteTexture(key, property.textureValue);
                    }
                    if (detail || !SupportsPrimaryHeight(material)) { args.Add(null); args.Add(1f); }
                    args.Add(properties[detail ? "_DetailPackedMap" : "_PackedMap"]);
                    return args.ToArray();
                }

                internal override Texture2D Bake(Material material, bool detail, object[] arguments) =>
                    (Texture2D)pack.Invoke(null, arguments);
            }

            private sealed class ChannelPacking : PackingApi
            {
                internal override string ShaderName => "Hidden/Mochie/ChannelPacker";
                private readonly MethodInfo pack, packDetail;
                private readonly ConstructorInfo channel;

                private ChannelPacking(MethodInfo pack, MethodInfo packDetail, ConstructorInfo channel)
                { this.pack = pack; this.packDetail = packDetail; this.channel = channel; }

                internal static ChannelPacking TryBind(Type packer, Type editorType)
                {
                    Type type = packer.GetNestedType("Channel");
                    if (type == null) return null;
                    var pack = Method(packer, "PackTextures", typeof(Material), typeof(string), type, type, type, type);
                    var channel = type.GetConstructor(new[] { typeof(Texture), typeof(int), typeof(float), typeof(float), typeof(bool) });
                    var detail = editorType.GetMethod("PackDetailTextures", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                        null, new[] { typeof(Material) }, null);
                    return pack?.ReturnType == typeof(Texture2D) && channel != null && detail?.ReturnType == typeof(bool)
                        ? new ChannelPacking(pack, detail, channel) : null;
                }

                internal override object[] Arguments(Material material, bool detail, BinaryWriter key)
                {
                    if (detail)
                    {
                        // Mochie's Standard inspector chooses the shared alpha map and neutral values
                        // for missing maps from the mask and blend modes. Let it do that work.
                        key.Write(material.GetInt("_DetailMaskMode"));
                        foreach (string name in DetailMaps)
                        {
                            WriteTexture(key, material.GetTexture(name));
                            key.Write(material.GetInt(name.Substring(0, name.Length - 3) + "Blend"));
                        }
                        return new object[] { material };
                    }

                    var args = new List<object> { material, "_PackedMap" };
                    // Pass an empty alpha channel on Mobile. Using the same key as desktop with
                    // no height map allows those materials to share the same RGB PNG.
                    foreach (string name in PrimaryMaps)
                    {
                        Texture texture = name == "_HeightMap" && !SupportsPrimaryHeight(material)
                            ? null : material.GetTexture(name);
                        WriteTexture(key, texture);
                        // Standard samples green using shared UVs. Pack at unit strength to retain
                        // editable sliders and allow otherwise identical materials to share pixels.
                        args.Add(channel.Invoke(new object[] { texture, 1, 1f, 1f, name == "_OcclusionMap" }));
                    }
                    return args.ToArray();
                }

                internal override Texture2D Bake(Material material, bool detail, object[] arguments)
                {
                    string destination = detail ? "_DetailPackedMap" : "_PackedMap";
                    // Mochie can overwrite its own previous output. It may be shared by another material.
                    material.SetTexture(destination, null);
                    if (!detail) return (Texture2D)pack.Invoke(null, arguments);
                    return (bool)packDetail.Invoke(null, arguments) ? material.GetTexture(destination) as Texture2D : null;
                }
            }

            internal void Pack(Material material, bool detail, Dictionary<string, Texture2D> outputs, Result result)
            {
                if (!Eligible(material, detail)) throw new InvalidOperationException("Material is no longer eligible for packing.");
                object[] arguments;
                string cacheKey;
                using (var bytes = new MemoryStream())
                using (var key = new BinaryWriter(bytes))
                {
                    key.Write(detail);
                    arguments = api.Arguments(material, detail, key);
                    key.Flush();
                    cacheKey = Convert.ToBase64String(bytes.ToArray());
                }
                if (outputs.TryGetValue(cacheKey, out Texture2D shared))
                {
                    Configure(material, detail, shared);
                    result.Reused++;
                    return;
                }
                RenderTexture previous = RenderTexture.active;
                bool srgb = GL.sRGBWrite;
                Texture2D output;
                try { GL.sRGBWrite = false; output = api.Bake(material, detail, arguments); }
                finally { RenderTexture.active = previous; GL.sRGBWrite = srgb; }
                string packedProperty = detail ? "_DetailPackedMap" : "_PackedMap";
                if (output == null || material.GetTexture(packedProperty) != output)
                    throw new InvalidOperationException("Mochie did not assign the packed texture.");
                Configure(material, detail, output);
                outputs.Add(cacheKey, output);
                result.Outputs.Add(AssetDatabase.GetAssetPath(output));
            }

            private void Configure(Material material, bool detail, Texture2D output)
            {
                string prefix = detail ? "_Detail" : "_";
                string packedProperty = prefix + "PackedMap";
                string path = output != null ? AssetDatabase.GetAssetPath(output) : "";
                if (output == null || !path.StartsWith("Assets/", StringComparison.Ordinal) || !File.Exists(path))
                    throw new InvalidOperationException("Mochie did not return and assign a saved packed texture.");
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer == null || importer.sRGBTexture) throw new InvalidOperationException("Packed texture was not imported as linear: " + path);
                material.SetTexture(packedProperty, output);
                material.SetTextureScale(packedProperty, Vector2.one);
                material.SetTextureOffset(packedProperty, Vector2.zero);
                material.SetFloat(detail ? "_DetailWorkflow" : "_PrimaryWorkflow", 1);
                material.SetFloat(prefix + "OcclusionChannel", 0);
                material.SetFloat(prefix + "RoughnessChannel", 1);
                material.SetFloat(prefix + "MetallicChannel", 2);
                if (!detail)
                {
                    if (SupportsPrimaryHeight(material))
                    {
                        material.SetFloat("_HeightChannel", 3);
                        material.SetFloat("_PackedHeight", material.GetTexture("_HeightMap") != null ? 1 : 0);
                    }
                    foreach (string channel in new[] { "Metallic", "Roughness", "Occlusion" })
                        material.SetFloat("_Packed" + channel + "Strength", material.GetFloat("_" + channel + "Strength"));
                }
                else
                {
                    // Separate workflow does not blend absent detail maps. Packed workflow samples all channels.
                    foreach (string channel in new[] { "Occlusion", "Roughness", "Metallic" })
                        if (material.GetTexture(prefix + channel + "Map") == null) material.SetFloat(prefix + channel + "Strength", 0);
                }
                keywords.Invoke(editor, new object[] { material });
                blend.Invoke(null, new object[] { material });
                if (!material.IsKeywordEnabled(detail ? "_WORKFLOW_DETAIL_PACKED_ON" : "_WORKFLOW_PACKED_ON"))
                    throw new InvalidOperationException("Mochie did not enable the packed-workflow keyword.");
            }
        }
    }
}
