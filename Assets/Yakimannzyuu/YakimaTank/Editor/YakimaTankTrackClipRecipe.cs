using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>履帯の側。作る側の指定と、診断が指す側に使う。</summary>
    [Flags]
    public enum YakimaTankTrackSides
    {
        None = 0,
        Left = 1,
        Right = 2,
        Both = Left | Right
    }

    /// <summary>
    /// 履帯のクリップを作る入力（#17。Editor 専用）。1 つの設定に 1 個で、その設定の GUID のフォルダに置く。
    /// レシピから設定を指し、設定・生成車両からレシピは指さない（一方向）。周期は設定が正本なので、ここには持たない。
    /// 再生する対象は設定の leftTrackTarget・rightTrackTarget で、ここの識別は、確かめたときの対象と今の対象を照らすためだけに使う。
    /// 左右ごとに、正規の出力として保存したクリップの識別（所有の記録）も持つ。
    /// </summary>
    public sealed class YakimaTankTrackClipRecipe : ScriptableObject
    {
        /// <summary>利用者の Assets の下の、履帯のクリップの置き場所。</summary>
        public const string OutputRoot = "Assets/YakimaTank Generated/TrackClips";

        public const string RecipeFileName = "TrackRecipe.asset";

        public YakimaTankSetupSettingsV0_8 settings;
        public YakimaTankTrackClipSideRecipe left = new YakimaTankTrackClipSideRecipe();
        public YakimaTankTrackClipSideRecipe right = new YakimaTankTrackClipSideRecipe();

        public YakimaTankTrackClipSideRecipe Side(YakimaTankTrackSides side)
        {
            switch (side)
            {
                case YakimaTankTrackSides.Left:
                    return left;
                case YakimaTankTrackSides.Right:
                    return right;
                default:
                    throw new ArgumentException("左か右の 1 つを指定してください: " + side, nameof(side));
            }
        }

        /// <summary>保存していない新しいレシピ。保存は、クリップと設定と一緒に行う。</summary>
        public static YakimaTankTrackClipRecipe CreateFor(YakimaTankSetupSettingsV0_8 settings)
        {
            var recipe = CreateInstance<YakimaTankTrackClipRecipe>();
            recipe.name = "TrackRecipe";
            recipe.settings = settings;
            return recipe;
        }

        /// <summary>
        /// 設定アセットの GUID のフォルダ。設定・モデルの表示名や Prefab の出力名を変えても変わらず、複製した設定は別になる。
        /// 設定がアセットでなければ null。
        /// </summary>
        public static string FolderFor(YakimaTankSetupSettingsV0_8 settings, string root = OutputRoot)
        {
            string guid = settings == null ? null : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings));
            return string.IsNullOrEmpty(guid) ? null : root + "/" + guid;
        }

        public static string PathFor(YakimaTankSetupSettingsV0_8 settings, string root = OutputRoot)
        {
            string folder = FolderFor(settings, root);
            return folder == null ? null : folder + "/Editor/" + RecipeFileName;
        }

        /// <summary>設定のフォルダにあるレシピ。なければ null。中の設定がこの設定かは <see cref="YakimaTankTrackClipGenerator.Resolve"/> が確かめる。</summary>
        public static YakimaTankTrackClipRecipe Find(YakimaTankSetupSettingsV0_8 settings, string root = OutputRoot)
        {
            string path = PathFor(settings, root);
            return path == null ? null : AssetDatabase.LoadAssetAtPath<YakimaTankTrackClipRecipe>(path);
        }
    }

    /// <summary>
    /// 片側の入力。シェイプは名前で持ち、メッシュの中の番号は持たない（読み込み直しで並びが変わっても、別のシェイプを選ばないため）。
    /// ポーズは前進の順で、各ポーズは採用したシェイプと同じ並びの重み（0〜100）。
    /// </summary>
    [Serializable]
    public sealed class YakimaTankTrackClipSideRecipe
    {
        [Tooltip("確かめたときの元のモデル")]
        public YakimaTankAssetIdentity model = new YakimaTankAssetIdentity();

        [Tooltip("確かめたときの対象の、元のモデルの中の階層パス（YakimaTankModelPaths の形）")]
        public string targetPath = string.Empty;

        [Tooltip("確かめたときの対象のメッシュ")]
        public YakimaTankAssetIdentity mesh = new YakimaTankAssetIdentity();

        [Tooltip("採用したシェイプの名前")]
        public List<string> shapes = new List<string>();

        [Tooltip("前進の順のポーズ。i 番目（0 から）を位相 i/N に置く")]
        public List<YakimaTankTrackClipPose> poses = new List<YakimaTankTrackClipPose>();

        [Tooltip("位相 1 の終端に、先頭のポーズではなく endPose を置く（1 つのシェイプの 0→100 で 1 ピッチ進むモデル）")]
        public bool useEndPose;

        public YakimaTankTrackClipPose endPose = new YakimaTankTrackClipPose();

        [Tooltip("このレシピが正規の出力として保存したクリップ。上書きしてよいかを確かめるのに使う")]
        public YakimaTankAssetIdentity output = new YakimaTankAssetIdentity();

        public bool IsConfirmed => model != null && !string.IsNullOrEmpty(model.guid);

        /// <summary>採用するシェイプを決め、ポーズを「そのシェイプだけ 100、ほかは 0」の行で、同じ順に作り直す。終端は先頭に戻す。</summary>
        public void UseShapes(IEnumerable<string> names)
        {
            shapes = names.ToList();
            poses = shapes.Select((_, row) => new YakimaTankTrackClipPose
            {
                weights = shapes.Select((__, column) => column == row ? YakimaTankTrackClipGenerator.MaxWeight : 0f).ToList()
            }).ToList();
            useEndPose = false;
            endPose = new YakimaTankTrackClipPose();
        }

        public void MovePose(int from, int to)
        {
            YakimaTankTrackClipPose pose = poses[from];
            poses.RemoveAt(from);
            poses.Insert(to, pose);
        }
    }

    [Serializable]
    public sealed class YakimaTankTrackClipPose
    {
        public List<float> weights = new List<float>();
    }

    /// <summary>アセットの識別（GUID と local file ID）。名前は表示にだけ使う。</summary>
    [Serializable]
    public sealed class YakimaTankAssetIdentity
    {
        public string guid = string.Empty;
        public long localId;
        public string name = string.Empty;

        public static YakimaTankAssetIdentity Of(Object asset)
        {
            if (asset == null || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId))
            {
                return new YakimaTankAssetIdentity();
            }

            return new YakimaTankAssetIdentity { guid = guid, localId = localId, name = asset.name };
        }

        public bool SameAs(YakimaTankAssetIdentity other)
        {
            return other != null && guid == other.guid && localId == other.localId;
        }
    }
}
