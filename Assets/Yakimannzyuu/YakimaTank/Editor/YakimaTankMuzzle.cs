using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>砲口の位置をどこから採ったか。</summary>
    internal enum YakimaTankMuzzleSource
    {
        None,

        /// <summary>設定の明示砲口（turrets[0].muzzle）。</summary>
        Assigned,

        /// <summary>砲身の下の、名前に Muzzle を含む GameObject。</summary>
        Marker,

        /// <summary>砲身のメッシュの、車両の前方の端。</summary>
        MeshFront
    }

    /// <summary>砲口が砲身の下にないときの直し方の 1 つ。</summary>
    internal sealed class YakimaTankMuzzleFix
    {
        /// <summary>変える欄（砲身か砲口）。</summary>
        public string Field;

        /// <summary>欄に入れる部位。null なら指定を外す。</summary>
        public Transform Part;

        /// <summary>押すとどうなるか。選べないときは null。</summary>
        public string Effect;

        /// <summary>この直し方を選べない理由。選べるなら null。</summary>
        public string Problem;
    }

    /// <summary>
    /// 砲口の位置の決め方。明示砲口・砲口の印・砲身のメッシュの前の端の順に採る。
    /// 生成・保存の前後の検査・セットアップ画面が同じ順で求めるように、ここだけに置く。
    /// </summary>
    internal static class YakimaTankMuzzle
    {
        private const string OutsideBarrel = "砲口が、砲身の下（子孫）にありません。砲口は砲身と一緒に上下に回します。選び直すか、指定を外してください。";

        /// <summary>
        /// 砲口の位置を車両のルートの座標で求める。toVehicle はワールドから車両のルートの座標への変換。
        /// assigned は、呼ぶ側で <see cref="Problem"/> がないことを確かめた明示砲口（なければ null）。
        /// </summary>
        internal static bool TryLocate(Transform barrel, Transform assigned, Matrix4x4 toVehicle, out Vector3 position, out YakimaTankMuzzleSource source)
        {
            position = default;
            source = YakimaTankMuzzleSource.None;
            if (assigned != null)
            {
                position = toVehicle.MultiplyPoint3x4(assigned.position);
                source = YakimaTankMuzzleSource.Assigned;
                return true;
            }

            if (barrel == null)
            {
                return false;
            }

            Transform marker = YakimaTankSetupService.FindMuzzleMarker(barrel);
            if (marker != null)
            {
                position = toVehicle.MultiplyPoint3x4(marker.position);
                source = YakimaTankMuzzleSource.Marker;
                return true;
            }

            if (!YakimaTankBounds.TryGetBounds(barrel, toVehicle, out Bounds bounds, YakimaTankSetupService.GeneratedMuzzle(barrel)))
            {
                return false;
            }

            position = new Vector3(bounds.center.x, bounds.center.y, bounds.max.z);
            source = YakimaTankMuzzleSource.MeshFront;
            return true;
        }

        /// <summary>要素 0 の明示砲口が使えない理由。未指定か、使えるなら null。</summary>
        internal static string Problem(YakimaTankSetupSettingsV0_8 settings)
        {
            YakimaTankTurretEntry first = settings.FirstTurret;
            if (first == null)
            {
                return null;
            }

            Transform muzzle = first.muzzle;
            if (muzzle == null)
            {
                // 消えた部位への参照も null に見える。未指定として扱うと、指定と違う位置から黙って撃つ車両ができる。
                SerializedProperty property = new SerializedObject(settings).FindProperty($"{nameof(settings.turrets)}.Array.data[0].{nameof(first.muzzle)}");
                return property.objectReferenceInstanceIDValue == 0
                    ? null
                    : "指定した砲口が見つかりません。選び直すか、指定を外してください。";
            }

            GameObject model = settings.modelPrefab;
            if (model == null || !YakimaTankSetupValidator.BelongsTo(muzzle, model, AssetDatabase.GetAssetPath(model)))
            {
                return "砲口が、元のモデルの中を指していません。選び直すか、指定を外してください。";
            }

            return first.barrel != null && (muzzle == first.barrel || !muzzle.IsChildOf(first.barrel))
                ? OutsideBarrel
                : null;
        }

        /// <summary>砲口が砲身の下にないときの直し方。ほかの理由で使えない砲口と、使える砲口では空。見るだけで、設定には書かない。</summary>
        internal static IReadOnlyList<YakimaTankMuzzleFix> Fixes(YakimaTankSetupSettingsV0_8 settings)
        {
            // 砲身が今のモデルの外なら、砲口ではなく砲身を選び直すのが先。正しい砲口を外させない。
            if (Problem(settings) != OutsideBarrel || settings.FirstTurret.barrel.root != settings.modelPrefab.transform)
            {
                return new YakimaTankMuzzleFix[0];
            }

            return new[] { ParentFix(settings), ClearFix(settings.FirstTurret.barrel) };
        }

        /// <summary>
        /// 見せた直し方を 1 つだけ設定に書く（Undo 1 回で戻る）。書けたら null、書けなければ理由。
        /// 書く直前に今の設定から調べ直し、見せた内容と違えば何も書かない。
        /// </summary>
        internal static string Apply(YakimaTankSetupSettingsV0_8 settings, YakimaTankMuzzleFix shown)
        {
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(settings);
            if (unsupported != null)
            {
                return unsupported;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return "Play 中は設定を変えられません。";
            }

            YakimaTankMuzzleFix current = Fixes(settings).FirstOrDefault(fix => fix.Field == shown.Field);
            if (current == null || current.Part != shown.Part || current.Effect != shown.Effect || current.Problem != shown.Problem)
            {
                return "直し方の候補が変わりました。何も書いていません。確かめ直してください。";
            }

            return current.Problem ?? YakimaTankPartFields.Edit(settings, "砲口の直し方を反映",
                serialized => YakimaTankPartFields.Find(serialized, current.Field).objectReferenceValue = current.Part,
                () => YakimaTankPartFields.CurrentId(settings, current.Field) == (current.Part == null ? 0 : current.Part.GetInstanceID()));
        }

        /// <summary>砲身と砲口の両方を子孫に持つ、いちばん近い親を砲身にする。</summary>
        private static YakimaTankMuzzleFix ParentFix(YakimaTankSetupSettingsV0_8 settings)
        {
            Transform root = settings.modelPrefab.transform;
            Transform turret = settings.FirstTurret.turret;
            Transform barrel = settings.FirstTurret.barrel;
            var fix = new YakimaTankMuzzleFix { Field = YakimaTankSetupValidator.BarrelField };
            if (barrel.IsChildOf(settings.FirstTurret.muzzle))
            {
                // 上の親を砲身にすれば Error は消えるが、砲身の先でなく、付け根などの原点から撃つ車両になる。
                fix.Problem = "砲口に、砲身そのものか砲身を含む部位が入っています。砲身の先にある部位を、砲口に選び直してください。";
                return fix;
            }

            Transform parent = settings.FirstTurret.muzzle.parent;
            while (!barrel.IsChildOf(parent))
            {
                parent = parent.parent;
            }

            fix.Part = parent;
            if (turret == null || turret.root != root)
            {
                fix.Problem = "先に、今のモデルの砲塔を選んでください。砲身にできるのは、砲塔の下の部位だけです。";
            }
            else if (parent == turret)
            {
                fix.Problem = $"共通の親が砲塔そのもの（{PathOf(parent, root)}）なので、砲身にできません。";
            }
            else if (!parent.IsChildOf(turret))
            {
                fix.Problem = $"共通の親（{PathOf(parent, root)}）が砲塔の下にないので、砲身にできません。";
            }
            else
            {
                fix.Effect = $"砲身を {PathOf(parent, root)} に変えます。その下の部位がすべて一緒に上下に回り、回る中心はこの部位の位置になります。";
            }

            return fix;
        }

        private static YakimaTankMuzzleFix ClearFix(Transform barrel)
        {
            // どこから採るかだけを見るので、座標の変換は要らない。
            bool found = TryLocate(barrel, null, Matrix4x4.identity, out _, out YakimaTankMuzzleSource source);
            return new YakimaTankMuzzleFix
            {
                Field = YakimaTankSetupValidator.MuzzleField,
                Effect = found ? $"砲身は変えません。砲口は「{Text(source)}」の位置になります。" : null,
                Problem = found ? null : "砲身の下にメッシュも砲口の印もないので、指定を外すと砲口の位置を決められません。"
            };
        }

        private static string PathOf(Transform part, Transform root)
        {
            return part == root ? "(ルート)" : YakimaTankModelPaths.GetPath(part, root);
        }

        /// <summary>砲口をどこから採ったかの、画面に出す文。</summary>
        internal static string Text(YakimaTankMuzzleSource source)
        {
            switch (source)
            {
                case YakimaTankMuzzleSource.Assigned: return "指定した砲口";
                case YakimaTankMuzzleSource.Marker: return $"砲身の下の、名前に {YakimaTankSetupService.MuzzleMarker} を含む部位";
                default: return "砲身のメッシュの前の端";
            }
        }
    }
}
