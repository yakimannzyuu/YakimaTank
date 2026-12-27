using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 設定に書く内容。対応はモデルの中の階層パス（YakimaTankModelPaths）で指定する。
    /// 辞書の項目は、キーがなければ今の値を残し、値が null なら解除（空）にする。
    /// </summary>
    public sealed class SettingsRequest
    {
        public string ModelPath;
        public string BodyPath;
        public string[] LeftWheelPaths;
        public string[] RightWheelPaths;

        /// <summary>
        /// 左右の転輪を、モデルの階層（<see cref="YakimaTankWheelPicker"/> の形）から拾って書く。
        /// 形に合わないモデルでは転輪を変えず、<see cref="SettingsWriteResult.Notes"/> に理由を返す。
        /// <see cref="LeftWheelPaths"/>・<see cref="RightWheelPaths"/> と一緒には指定できない。
        /// </summary>
        public bool PickWheels;

        /// <summary>砲塔のリストの要素 0 の砲塔。空文字なら解除。<see cref="ModelReferences"/> の「turrets[0].turret」と同じ所に書く。</summary>
        public string TurretPath;

        /// <summary>砲塔のリストの要素 0 の砲身。空文字なら解除。<see cref="ModelReferences"/> の「turrets[0].barrel」と同じ所に書く。</summary>
        public string BarrelPath;

        public string OutputPrefabPath;

        internal bool RecordUndo = true;

        /// <summary>数値などの値。キーは設定アセットのフィールド名。値は数か、Vector3 なら [x, y, z]、許した項目だけ bool。</summary>
        public readonly Dictionary<string, object> Values = new Dictionary<string, object>();

        /// <summary>
        /// 元のモデルの中の 1 つを指す項目。キーは leftTrackTarget・rightTrackTarget と、砲塔のリストの要素の項目（turrets[0].turret・turrets[0].barrel）。
        /// 値は階層パス（空文字はモデルのルート）。
        /// </summary>
        public readonly Dictionary<string, string> ModelReferences = new Dictionary<string, string>();

        /// <summary>元のモデルの中を指す配列（leftExtraWheels・rightExtraWheels）。値は階層パスの配列で、順番どおりに書く。</summary>
        public readonly Dictionary<string, string[]> ModelReferenceArrays = new Dictionary<string, string[]>();

        /// <summary>外部のアセット（音・履帯のクリップ・演出の Prefab）。</summary>
        public readonly Dictionary<string, SettingsAssetReference> Assets = new Dictionary<string, SettingsAssetReference>();
    }

    /// <summary>
    /// 外部のアセットの指定。1 つのファイルに同じ型のアセットが複数あるとき（FBX の中の複数のクリップなど）は、
    /// 名前か local file ID で 1 つに決める。決まらなければ書かない。
    /// </summary>
    public sealed class SettingsAssetReference
    {
        public string Path;

        /// <summary>サブアセットの名前（任意）。</summary>
        public string Name;

        /// <summary>サブアセットの local file ID（任意。0 なら使わない）。同じ名前が並ぶときに使う。</summary>
        public long LocalFileId;
    }

    public sealed class SettingsWriteResult
    {
        public bool Succeeded;
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Written = new List<string>();

        /// <summary>書いたときの知らせ（転輪を階層から拾ったか、拾わなかった理由）。書かなかったときは空。</summary>
        public readonly List<string> Notes = new List<string>();
    }

    /// <summary>
    /// 階層パスとアセットの指定で設定アセットを書く。解決できない指定・書けない項目が 1 つでもあれば、何も書かない。
    /// 書ける値は、対応・出力先と、数値・ベクトル・許した bool・演出の素材と対象（配置 ID などは配置の処理だけが書く）。
    /// 左右の転輪は、パスの代わりに、モデルの決まった形の階層から拾って書くこともできる（<see cref="SettingsRequest.PickWheels"/>）。
    /// </summary>
    public static class YakimaTankSettingsWriter
    {
        private static readonly HashSet<string> ProtectedFields = new HashSet<string>
        {
            nameof(YakimaTankSetupSettingsV0_8.schemaVersion),
            nameof(YakimaTankSetupSettingsV0_8.placementId),
            nameof(YakimaTankSetupSettingsV0_8.hasPlacement),
            nameof(YakimaTankSetupSettingsV0_8.placementPosition),
            nameof(YakimaTankSetupSettingsV0_8.placementRotation)
        };

        private static readonly HashSet<string> BoolFields = new HashSet<string>
        {
            nameof(YakimaTankSetupSettingsV0_8.animateRoadWheels),
            nameof(YakimaTankSetupSettingsV0_8.invertLeftWheels),
            nameof(YakimaTankSetupSettingsV0_8.invertRightWheels)
        };

        private static readonly HashSet<string> AssetFields = new HashSet<string>
        {
            nameof(YakimaTankSetupSettingsV0_8.engineLoopClip),
            nameof(YakimaTankSetupSettingsV0_8.fireClip),
            nameof(YakimaTankSetupSettingsV0_8.leftTrackClip),
            nameof(YakimaTankSetupSettingsV0_8.rightTrackClip),
            nameof(YakimaTankSetupSettingsV0_8.muzzleFlashPrefab),
            nameof(YakimaTankSetupSettingsV0_8.impactEffectPrefab),
            nameof(YakimaTankSetupSettingsV0_8.destroyedEffectPrefab),
            nameof(YakimaTankSetupSettingsV0_8.destroyedBurstPrefab)
        };

        private static readonly HashSet<string> RendererFields = new HashSet<string>
        {
            nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget),
            nameof(YakimaTankSetupSettingsV0_8.rightTrackTarget)
        };

        private static readonly HashSet<string> TransformArrayFields = new HashSet<string>
        {
            nameof(YakimaTankSetupSettingsV0_8.leftExtraWheels),
            nameof(YakimaTankSetupSettingsV0_8.rightExtraWheels)
        };

        public static SettingsWriteResult Write(string settingsPath, SettingsRequest request)
        {
            var result = new SettingsWriteResult();
            if (string.IsNullOrEmpty(settingsPath) || !settingsPath.StartsWith("Assets/") || !settingsPath.EndsWith(".asset"))
            {
                result.Errors.Add("設定アセットのパスは Assets/ の下の .asset にしてください: " + settingsPath);
                return result;
            }

            // 既存のアセットは、型と設定版を最初に確かめる（RF-01）。旧設定・未知の版には何も書かない。
            Object existing = AssetDatabase.LoadMainAssetAtPath(settingsPath);
            bool creating = existing == null;
            if (!creating)
            {
                string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(existing);
                if (unsupported != null)
                {
                    result.Errors.Add(existing is YakimaTankSetupSettingsV0_8 || existing is YakimaTankSetupSettings
                        ? unsupported + " " + settingsPath
                        : "そのパスには別のアセットがあります: " + settingsPath);
                    return result;
                }
            }

            var settings = existing as YakimaTankSetupSettingsV0_8;

            YakimaTankSetupSettingsV0_8 target = creating ? ScriptableObject.CreateInstance<YakimaTankSetupSettingsV0_8>() : settings;
            GameObject model = target.modelPrefab;
            if (!string.IsNullOrEmpty(request.ModelPath))
            {
                model = AssetDatabase.LoadAssetAtPath<GameObject>(request.ModelPath);
                if (model == null)
                {
                    result.Errors.Add("モデルを読めません: " + request.ModelPath);
                }
            }

            var pending = new List<Action>();
            CollectModelReferences(request, target, model, result, pending);

            if (request.OutputPrefabPath != null)
            {
                pending.Add(() => target.outputPrefabPath = request.OutputPrefabPath);
            }

            CollectValues(request, target, result, pending);
            CollectAssets(request, target, result, pending);

            if (result.Errors.Count > 0)
            {
                if (creating)
                {
                    Object.DestroyImmediate(target);
                }

                return result;
            }

            if (!creating && request.RecordUndo)
            {
                Undo.RecordObject(target, "YakimaTank の設定");
            }

            foreach (Action apply in pending)
            {
                apply();
            }

            if (creating)
            {
                string folder = Path.GetDirectoryName(settingsPath)?.Replace('\\', '/');
                EnsureFolder(folder);
                AssetDatabase.CreateAsset(target, settingsPath);
            }

            EditorUtility.SetDirty(target);
            AssetDatabase.SaveAssetIfDirty(target);
            result.Written.Add(settingsPath);
            result.Succeeded = true;
            return result;
        }

        private static void CollectModelReferences(SettingsRequest request, YakimaTankSetupSettingsV0_8 target, GameObject model, SettingsWriteResult result, List<Action> pending)
        {
            // 砲塔と砲身は、要素を指す名前（turrets[0].turret）と、前からの TurretPath・BarrelPath のどちらでも書ける。
            // 書く所は同じ要素 0。両方で同じ所を指したら、どちらを採るかを決めずに断る。
            // 要素 0 の砲口（turrets[0].muzzle）と要素 1 以降は、書けない項目として断る。砲口は人が画面か Inspector で選ぶ物で、
            // 公開の入力は広げないと決めたため（セットアップ画面の仕上げの SPEC の SUP-MUZ-01）。
            bool hasTurret = request.TurretPath != null;
            bool hasBarrel = request.BarrelPath != null;
            string turretPath = string.IsNullOrEmpty(request.TurretPath) ? null : request.TurretPath;
            string barrelPath = string.IsNullOrEmpty(request.BarrelPath) ? null : request.BarrelPath;
            var renderers = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, string> pair in request.ModelReferences)
            {
                if (pair.Key == YakimaTankSetupValidator.TurretField || pair.Key == YakimaTankSetupValidator.BarrelField)
                {
                    bool isTurret = pair.Key == YakimaTankSetupValidator.TurretField;
                    if (isTurret ? hasTurret : hasBarrel)
                    {
                        result.Errors.Add($"{pair.Key} を 2 通りの書き方で指定しています（{(isTurret ? nameof(request.TurretPath) : nameof(request.BarrelPath))} と同じ所）。");
                        continue;
                    }

                    if (isTurret)
                    {
                        hasTurret = true;
                        turretPath = pair.Value;
                    }
                    else
                    {
                        hasBarrel = true;
                        barrelPath = pair.Value;
                    }
                }
                else if (RendererFields.Contains(pair.Key))
                {
                    renderers.Add(pair);
                }
                else
                {
                    result.Errors.Add("書けない項目です: " + pair.Key);
                }
            }

            foreach (string key in request.ModelReferenceArrays.Keys.Where(key => !TransformArrayFields.Contains(key)))
            {
                result.Errors.Add("書けない項目です: " + key);
            }

            // 拾った転輪とパスの転輪のどちらを採るかを決めずに断る（砲塔の 2 通りの書き方と同じ）。
            if (request.PickWheels && (request.LeftWheelPaths != null || request.RightWheelPaths != null))
            {
                result.Errors.Add($"転輪を階層から拾う指定（{nameof(request.PickWheels)}）と、転輪のパスを一緒に指定しています。");
            }

            if (model != null && request.ModelPath != null)
            {
                pending.Add(() => target.modelPrefab = model);
            }

            bool writes = request.BodyPath != null || request.LeftWheelPaths != null || request.RightWheelPaths != null || request.PickWheels ||
                          hasTurret || hasBarrel || renderers.Count > 0 || request.ModelReferenceArrays.Keys.Any(TransformArrayFields.Contains);
            if (!writes)
            {
                return;
            }

            if (model == null)
            {
                // 指定したモデルを読めなかったときは、「モデルが要る」を重ねない（直す所はモデルのパスだけ）。
                if (string.IsNullOrEmpty(request.ModelPath))
                {
                    result.Errors.Add("対応を書くには、元のモデルが要ります。");
                }

                return;
            }

            Transform root = model.transform;
            Transform Resolve(string path)
            {
                if (YakimaTankModelPaths.TryResolve(root, path, out Transform resolved, out string error))
                {
                    return resolved;
                }

                result.Errors.Add(error);
                return null;
            }

            if (request.BodyPath != null)
            {
                Transform body = Resolve(request.BodyPath);
                pending.Add(() => target.body = body);
            }

            if (request.LeftWheelPaths != null)
            {
                Transform[] wheels = request.LeftWheelPaths.Select(Resolve).ToArray();
                pending.Add(() => target.leftWheels = wheels);
            }

            if (request.RightWheelPaths != null)
            {
                Transform[] wheels = request.RightWheelPaths.Select(Resolve).ToArray();
                pending.Add(() => target.rightWheels = wheels);
            }

            // 知らせは書いたときだけ返す。ほかの指定の誤りで書かなかったのに「拾った」と言わないため。
            if (request.PickWheels)
            {
                if (YakimaTankWheelPicker.TryPick(root, out Transform[] left, out Transform[] right, out string reason))
                {
                    pending.Add(() =>
                    {
                        target.leftWheels = left;
                        target.rightWheels = right;
                        result.Notes.Add($"転輪を {YakimaTankWheelPicker.RootName} の階層から拾いました（左 {left.Length}・右 {right.Length}）。");
                    });
                }
                else
                {
                    pending.Add(() => result.Notes.Add("転輪は変えていません。" + reason));
                }
            }

            if (hasTurret || hasBarrel)
            {
                Transform turret = turretPath == null ? null : Resolve(turretPath);
                Transform barrel = barrelPath == null ? null : Resolve(barrelPath);
                pending.Add(() => target.SetFirstTurret(
                    hasTurret ? turret : target.FirstTurret?.turret,
                    hasBarrel ? barrel : target.FirstTurret?.barrel));
            }

            foreach (KeyValuePair<string, string> pair in renderers)
            {
                FieldInfo field = SettingsField(pair.Key);
                SkinnedMeshRenderer renderer = null;
                if (pair.Value != null)
                {
                    Transform transform = Resolve(pair.Value);
                    renderer = transform == null ? null : transform.GetComponent<SkinnedMeshRenderer>();
                    if (transform != null && renderer == null)
                    {
                        result.Errors.Add($"{pair.Key}: 「{pair.Value}」に SkinnedMeshRenderer がありません。");
                    }
                }

                pending.Add(() => field.SetValue(target, renderer));
            }

            foreach (KeyValuePair<string, string[]> pair in request.ModelReferenceArrays.Where(pair => TransformArrayFields.Contains(pair.Key)))
            {
                FieldInfo field = SettingsField(pair.Key);
                string[] paths = pair.Value ?? new string[0];
                if (paths.Any(path => path == null))
                {
                    result.Errors.Add($"{pair.Key}: 配列の中に空の指定があります。外すときは配列から除いてください。");
                    continue;
                }

                Transform[] transforms = paths.Select(Resolve).ToArray();
                pending.Add(() => field.SetValue(target, transforms));
            }
        }

        private static void CollectValues(SettingsRequest request, YakimaTankSetupSettingsV0_8 target, SettingsWriteResult result, List<Action> pending)
        {
            foreach (KeyValuePair<string, object> pair in request.Values)
            {
                FieldInfo field = SettingsField(pair.Key);
                bool writable = field != null && !ProtectedFields.Contains(pair.Key) &&
                                (field.FieldType == typeof(float) || field.FieldType == typeof(Vector3) || BoolFields.Contains(pair.Key));
                if (!writable)
                {
                    result.Errors.Add("書けない値です: " + pair.Key);
                    continue;
                }

                if (!TryConvert(pair.Value, field.FieldType, out object converted))
                {
                    result.Errors.Add($"{pair.Key} の値を読めません: {pair.Value}");
                    continue;
                }

                pending.Add(() => field.SetValue(target, converted));
            }
        }

        private static void CollectAssets(SettingsRequest request, YakimaTankSetupSettingsV0_8 target, SettingsWriteResult result, List<Action> pending)
        {
            foreach (KeyValuePair<string, SettingsAssetReference> pair in request.Assets)
            {
                if (!AssetFields.Contains(pair.Key))
                {
                    result.Errors.Add("書けない項目です: " + pair.Key);
                    continue;
                }

                FieldInfo field = SettingsField(pair.Key);
                Object asset = null;
                if (pair.Value != null && !TryLoadAsset(pair.Value, field.FieldType, out asset, out string error))
                {
                    result.Errors.Add($"{pair.Key}: {error}");
                    continue;
                }

                pending.Add(() => field.SetValue(target, asset));
            }
        }

        /// <summary>
        /// 型の合うアセットを 1 つに決める。Prefab の項目はファイルの主のアセット（Prefab のルート）だけを候補にする。
        /// FBX が持つ「__preview__」のクリップは、Unity が表示のために作るものなので候補にしない。
        /// </summary>
        private static bool TryLoadAsset(SettingsAssetReference reference, Type type, out Object asset, out string error)
        {
            asset = null;
            error = null;
            if (string.IsNullOrEmpty(reference.Path))
            {
                error = "アセットのパスがありません。";
                return false;
            }

            Object main = AssetDatabase.LoadMainAssetAtPath(reference.Path);
            if (main == null)
            {
                error = "アセットを読めません: " + reference.Path;
                return false;
            }

            IEnumerable<Object> objects = type == typeof(GameObject) ? new[] { main } : AssetDatabase.LoadAllAssetsAtPath(reference.Path);
            List<Object> candidates = objects
                .Where(o => o != null && type.IsInstanceOfType(o) && !o.name.StartsWith("__preview__", StringComparison.Ordinal))
                .ToList();
            List<Object> matches = candidates
                .Where(o => reference.Name == null || o.name == reference.Name)
                .Where(o => reference.LocalFileId == 0 || LocalFileId(o) == reference.LocalFileId)
                .ToList();
            if (matches.Count == 1)
            {
                asset = matches[0];
                return true;
            }

            string list = string.Join(", ", candidates.Select(o => $"{o.name} ({LocalFileId(o)})"));
            error = candidates.Count == 0
                ? $"「{reference.Path}」に {type.Name} がありません。"
                : matches.Count == 0
                    ? $"「{reference.Path}」に指定の {type.Name} がありません。候補（名前と local file ID）: {list}"
                    : $"「{reference.Path}」の {type.Name} が {matches.Count} 個あり、1 つに決まりません。名前か local file ID で選んでください: {list}";
            return false;
        }

        private static long LocalFileId(Object asset)
        {
            return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string _, out long id) ? id : 0;
        }

        private static FieldInfo SettingsField(string name)
        {
            return typeof(YakimaTankSetupSettingsV0_8).GetField(name, BindingFlags.Public | BindingFlags.Instance);
        }

        private static bool TryConvert(object value, Type type, out object converted)
        {
            converted = null;

            // bool を数に読み替えない（true が 1 になると、取り違えても気づけない）。
            if (type == typeof(bool) || value is bool)
            {
                if (type == typeof(bool) && value is bool flag)
                {
                    converted = flag;
                    return true;
                }

                return false;
            }

            try
            {
                if (type == typeof(float))
                {
                    converted = Convert.ToSingle(value, CultureInfo.InvariantCulture);
                    return true;
                }

                if (value is System.Collections.IEnumerable list && !(value is string))
                {
                    float[] values = list.Cast<object>().Select(v => Convert.ToSingle(v, CultureInfo.InvariantCulture)).ToArray();
                    if (values.Length == 3)
                    {
                        converted = new Vector3(values[0], values[1], values[2]);
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                // 数にならない値は、下で読めないとして返す。
            }

            return false;
        }

        private static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
