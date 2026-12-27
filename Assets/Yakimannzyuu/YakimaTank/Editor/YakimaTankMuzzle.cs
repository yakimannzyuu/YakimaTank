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

    /// <summary>
    /// 砲口の位置の決め方。明示砲口・砲口の印・砲身のメッシュの前の端の順に採る。
    /// 生成・保存の前後の検査・セットアップ画面が同じ順で求めるように、ここだけに置く。
    /// </summary>
    internal static class YakimaTankMuzzle
    {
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
                ? "砲口が、砲身の下（子孫）にありません。砲口は砲身と一緒に上下に回します。選び直すか、指定を外してください。"
                : null;
        }
    }
}
