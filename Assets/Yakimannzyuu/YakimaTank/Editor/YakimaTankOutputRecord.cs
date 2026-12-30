using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>出力 Prefab と今の設定の対応（セットアップ画面の仕上げ SPEC の 1.3）。</summary>
    internal enum YakimaTankOutputState
    {
        /// <summary>出力先に Prefab がない。</summary>
        NotGenerated,

        /// <summary>生成が成功したときの設定・素材・出力が、今と同じ。</summary>
        Current,

        /// <summary>生成の後に、設定・素材・出力のどれかが変わった。</summary>
        Outdated,

        /// <summary>Prefab はあるが、この設定から生成した記録がない。</summary>
        Unverified
    }

    /// <summary>照合の結果。</summary>
    internal sealed class YakimaTankOutputStatus
    {
        internal YakimaTankOutputStatus(YakimaTankOutputState state, IReadOnlyList<string> changes = null)
        {
            State = state;
            Changes = changes ?? new string[0];
        }

        internal YakimaTankOutputState State { get; }

        /// <summary>生成の後に変わったもの（項目は変数名、素材と出力はアセットのパス）。</summary>
        internal IReadOnlyList<string> Changes { get; }
    }

    /// <summary>
    /// 共通の生成が保存後の検査まで成功したときの、入力（設定の値・素材の中身）と出力の控え。
    /// 設定アセットに書かないのは、照合の記録で設定の版と差分を増やさないため（D2-A）。Prefab のラベルや .meta に書かないのは、
    /// 記録が生成物の差分になり、別の PC で古い記録を今の結果と取り違えるため。Library を消したときと別の PC では「照合未確認」になる。
    /// </summary>
    internal static class YakimaTankOutputRecord
    {
        internal const string RecordRoot = "Library/YakimaTank/Outputs";

        // 記録の形を変えたら上げる。違う形の記録は読まず、「照合未確認」にする。
        private const int CurrentFormat = 1;

        /// <summary>初回の配置が書く項目。照合に入れると、生成して置いた直後に「再生成が必要」になる。</summary>
        private static readonly HashSet<string> PlacementFields = new HashSet<string>
        {
            nameof(Settings.placementId), nameof(Settings.hasPlacement), nameof(Settings.placementPosition), nameof(Settings.placementRotation)
        };

        /// <summary>
        /// 中身を見る素材の種類。生成が形・階層・カーブを読むものだけにする。
        /// 材質・テクスチャ・スクリプトは生成物が参照するだけで、変えても作り直しは要らない。
        /// </summary>
        private static readonly Type[] ReadTypes = { typeof(GameObject), typeof(Mesh), typeof(AnimationClip), typeof(AudioClip) };

        // 大きなモデルを、設定の数値を変えるたびに読み直さないための控え。
        private static readonly Dictionary<string, (long Time, long Length, string Hash)> Hashes = new Dictionary<string, (long, long, string)>();

        [Serializable]
        private sealed class Entry
        {
            public string name;
            public string value;
        }

        [Serializable]
        private sealed class Data
        {
            public int format;
            public Entry[] fields;
            public Entry[] files;
        }

        /// <summary>記録を書いた回数。画面が、外からの生成に気づくために見る。</summary>
        internal static int Version { get; private set; }

        internal static string PathFor(string settingsGuid)
        {
            return RecordRoot + "/" + settingsGuid + ".json";
        }

        /// <summary>
        /// 今の設定と出力を、対応するものとして控える。生成が成功したときだけ呼ぶ。
        /// 控えられなくても生成の成否は変えない。前の記録が残っても今の出力と合わないので、「現設定で生成済み」にはならない。
        /// </summary>
        internal static void Record(Settings settings)
        {
            Version++;
            string guid = YakimaTankGenerationPlan.SettingsGuid(settings);
            if (string.IsNullOrEmpty(guid))
            {
                return;
            }

            try
            {
                Hashes.Clear();
                Directory.CreateDirectory(RecordRoot);
                File.WriteAllText(PathFor(guid), JsonUtility.ToJson(Capture(settings)));
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"YakimaTank: 生成の記録を保存できませんでした。画面では配置の前に再生成が要ります: {exception.Message}");
            }
        }

        /// <summary>今の設定と出力を記録と比べる（何も書かない）。fresh なら、更新日時で省かずに素材を読み直す。</summary>
        internal static YakimaTankOutputStatus Evaluate(Settings settings, bool fresh = false)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath);
            if (prefab == null)
            {
                return new YakimaTankOutputStatus(YakimaTankOutputState.NotGenerated);
            }

            Data before = Load(YakimaTankGenerationPlan.SettingsGuid(settings));
            if (before == null)
            {
                return new YakimaTankOutputStatus(YakimaTankOutputState.Unverified);
            }

            if (fresh)
            {
                Hashes.Clear();
            }

            Data now = Capture(settings);
            string[] changes = Changed(before.fields, now.fields).Concat(Changed(before.files, now.files)).ToArray();
            if (changes.Length > 0)
            {
                return new YakimaTankOutputStatus(YakimaTankOutputState.Outdated, changes);
            }

            // 中身が同じでも、ほかの設定が同じ出力先へ生成した後なら、この設定の結果とは言えない。
            return new YakimaTankOutputStatus(YakimaTankGenerationPlan.IsAdoptedBy(prefab, settings)
                ? YakimaTankOutputState.Current
                : YakimaTankOutputState.Unverified);
        }

        /// <summary>生成の記録と、パス・GUID・中身がすべて今の出力と一致する設定の GUID。設定アセットがもうない記録も含む。</summary>
        internal static string[] FindOwners(string outputAsset)
        {
            if (!Directory.Exists(RecordRoot))
            {
                return new string[0];
            }

            string value = OutputValue(outputAsset);
            return Directory.GetFiles(RecordRoot, "*.json").Select(Path.GetFileNameWithoutExtension)
                .Where(guid => Load(guid)?.files.Any(file => file.value == value && string.Equals(file.name, outputAsset, StringComparison.OrdinalIgnoreCase)) == true)
                .ToArray();
        }

        private static string OutputValue(string path)
        {
            return AssetDatabase.AssetPathToGUID(path) + ":" + YakimaTankSetupService.FileHash(path);
        }

        private static Data Load(string settingsGuid)
        {
            if (string.IsNullOrEmpty(settingsGuid) || !File.Exists(PathFor(settingsGuid)))
            {
                return null;
            }

            try
            {
                var data = JsonUtility.FromJson<Data>(File.ReadAllText(PathFor(settingsGuid)));
                return data != null && data.format == CurrentFormat && data.fields != null && data.files != null ? data : null;
            }
            catch (Exception exception) when (exception is ArgumentException || exception is IOException || exception is UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static Data Capture(Settings settings)
        {
            string output = settings.outputPrefabPath;
            string controller = YakimaTankTrackDisplay.ControllerPath(output);

            // 出力の .meta は比べない。対応のラベルは Unity が後から書くので、生成の直後と中身が変わる。
            IEnumerable<Entry> outputs = new[] { output, controller }
                .Select(path => new Entry { name = path, value = OutputValue(path) });
            return new Data
            {
                format = CurrentFormat,
                fields = YakimaTankSetupService.SettingsFingerprint(settings)
                    .Where(pair => !PlacementFields.Contains(pair.Key))
                    .Select(pair => new Entry { name = pair.Key, value = pair.Value })
                    .ToArray(),
                files = outputs.Concat(Sources(settings).Select(path => new Entry { name = path, value = SourceHash(path) })).ToArray()
            };
        }

        /// <summary>生成が中身を読む素材と、その素材が使うモデル・メッシュなど。</summary>
        private static IEnumerable<string> Sources(Settings settings)
        {
            string[] assigned = new Object[]
                {
                    settings.modelPrefab, settings.leftTrackClip, settings.rightTrackClip, settings.engineLoopClip, settings.fireClip,
                    settings.muzzleFlashPrefab, settings.impactEffectPrefab, settings.destroyedEffectPrefab, settings.destroyedBurstPrefab
                }
                .Where(asset => asset != null)
                .Select(AssetDatabase.GetAssetPath)
                .Where(path => !string.IsNullOrEmpty(path))
                .Distinct()
                .ToArray();

            // 出力は別に控える。素材に自分の出力を割り当てた設定で、同じパスを二重に入れない。
            return AssetDatabase.GetDependencies(assigned, true)
                .Where(IsRead)
                .Union(assigned)
                .Except(new[] { settings.outputPrefabPath, YakimaTankTrackDisplay.ControllerPath(settings.outputPrefabPath) })
                .OrderBy(path => path, StringComparer.Ordinal);
        }

        private static bool IsRead(string path)
        {
            Type type = AssetDatabase.GetMainAssetTypeAtPath(path);
            return ReadTypes.Contains(type) ||
                   // メッシュをまとめるツールは、自分のデータのアセットの中にメッシュを入れることがある。
                   (typeof(ScriptableObject).IsAssignableFrom(type) && AssetDatabase.LoadAllAssetsAtPath(path).Any(asset => asset is Mesh));
        }

        /// <summary>素材のファイルと、取り込みの設定（.meta。大きさの倍率などで形が変わる）の中身。</summary>
        private static string SourceHash(string assetPath)
        {
            string path = FileUtil.GetPhysicalPath(assetPath);
            return CachedHash(path) + ":" + CachedHash(path + ".meta");
        }

        private static string CachedHash(string path)
        {
            var file = new FileInfo(Path.GetFullPath(path));
            if (!file.Exists)
            {
                return YakimaTankSetupService.FileHash(path);
            }

            if (Hashes.TryGetValue(path, out var known) && known.Time == file.LastWriteTimeUtc.Ticks && known.Length == file.Length)
            {
                return known.Hash;
            }

            string hash = YakimaTankSetupService.FileHash(path);
            Hashes[path] = (file.LastWriteTimeUtc.Ticks, file.Length, hash);
            return hash;
        }

        private static IEnumerable<string> Changed(IEnumerable<Entry> before, IEnumerable<Entry> now)
        {
            Dictionary<string, string> old = before.ToDictionary(entry => entry.name, entry => entry.value);
            Dictionary<string, string> current = now.ToDictionary(entry => entry.name, entry => entry.value);
            return old.Keys.Union(current.Keys)
                .Where(name => !old.TryGetValue(name, out string a) || !current.TryGetValue(name, out string b) || a != b);
        }
    }
}
