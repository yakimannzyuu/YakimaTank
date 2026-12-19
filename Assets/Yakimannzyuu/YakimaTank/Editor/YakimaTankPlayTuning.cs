using System;
using System.Collections.Generic;
using UdonSharpEditor;
using UnityEditor;
using UnityEngine;
using VRC.Udon;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// Play 中の調整（ADR 0008）。値は SetProgramVariable（W2）で書く。
    /// 再適用（C 案）は今の車両に書いて戻す。出し直し（A 案）は非アクティブで複製 → 登録 → 書く → アクティブ → 同じフレームで適用。
    /// 「書く → 登録」の順にすると、登録のときに Prefab の値で上書きされて消える（試作で確かめた）。
    /// </summary>
    public static class YakimaTankPlayTuning
    {
        public static void Reapply(UdonBehaviour vehicle, YakimaTankSetupSettingsV0_8 values)
        {
            RequirePlaying();
            if (vehicle == null)
            {
                throw new ArgumentNullException(nameof(vehicle), "再適用する車両がありません。");
            }

            WriteAll(values, vehicle.gameObject);
            vehicle.SendCustomEvent(nameof(YakimaTankVehicle._ApplySettingsAndReset));

            // 走行の演出は、新しい値を初期の向き・位相 0 から効かせる（基本演出 SPEC の FX-TUN-01）。
            // 出し直し（Respawn）では送らない。新しい複製の演出の Udon は、Start で同じ初期化をする。
            UdonBehaviour effects = YakimaTankRuntimeValues.FindBehaviour(vehicle.gameObject, typeof(YakimaTankVehicleEffects));
            if (effects != null)
            {
                effects.SendCustomEvent(nameof(YakimaTankVehicleEffects._ResetDriveDisplay));
            }
        }

        /// <summary>車両と、その座席・VR の入力・同期・武器・生存の状態・走行の演出に値を書き、座席のずらしを入れ直す。</summary>
        private static void WriteAll(YakimaTankSetupSettingsV0_8 values, GameObject root)
        {
            foreach (Type receiver in YakimaTankRuntimeValues.Receivers)
            {
                UdonBehaviour target = YakimaTankRuntimeValues.FindBehaviour(root, receiver);
                if (target != null)
                {
                    YakimaTankRuntimeValues.WriteToUdon(values, target);
                }
            }

            UdonBehaviour seat = YakimaTankRuntimeValues.FindBehaviour(root, typeof(YakimaTankSeat));
            if (seat != null)
            {
                seat.SendCustomEvent(nameof(YakimaTankSeat._ApplySeatOffset));
            }
        }

        public static GameObject Respawn(GameObject current, GameObject prefab, YakimaTankSetupSettingsV0_8 values)
        {
            RequirePlaying();
            if (prefab == null)
            {
                throw new ArgumentNullException(nameof(prefab), "生成 Prefab がありません。");
            }

            Vector3 position = Vector3.zero;
            Quaternion rotation = Quaternion.identity;
            Transform parent = null;
            var panels = new List<UdonBehaviour>();
            if (current != null)
            {
                parent = current.transform.parent;
                position = current.transform.position;
                rotation = current.transform.rotation;
                UdonBehaviour old = YakimaTankRuntimeValues.FindVehicle(current);
                if (old != null && old.GetProgramVariable(nameof(YakimaTankVehicle.hasSpawnPose)) is bool has && has)
                {
                    position = (Vector3)old.GetProgramVariable(nameof(YakimaTankVehicle.spawnPosition));
                    rotation = (Quaternion)old.GetProgramVariable(nameof(YakimaTankVehicle.spawnRotation));
                }

                if (old != null)
                {
                    panels = PanelsShowing(old, current);
                }

                Object.Destroy(current);
            }

            var holder = new GameObject("__YakimaTankRespawn");
            holder.SetActive(false);
            GameObject clone = Object.Instantiate(prefab, position, rotation, holder.transform);
            clone.name = prefab.name;
            RegisterAll(clone);
            UdonBehaviour vehicle = YakimaTankRuntimeValues.FindVehicle(clone);
            WriteAll(values, clone);
            vehicle.SetProgramVariable(nameof(YakimaTankVehicle.applyOnStart), false);
            clone.transform.SetParent(parent, true);
            Object.Destroy(holder);
            vehicle.SendCustomEvent(nameof(YakimaTankVehicle._ApplySettingsAndReset));
            foreach (UdonBehaviour panel in panels)
            {
                panel.SetProgramVariable(nameof(YakimaTankDebugPanel.vehicle), vehicle);
            }

            return clone;
        }

        /// <summary>
        /// 前の車両を表示しているデバッグ UI（読み込んでいるシーンから）。前の車両の中のものは車両と一緒に消えるので含めない。
        /// 車両とは別の Prefab なので、出し直しで参照を差し替えないと、消えた車両を指したまま止まる。
        /// </summary>
        private static List<UdonBehaviour> PanelsShowing(UdonBehaviour vehicle, GameObject vehicleRoot)
        {
            var panels = new List<UdonBehaviour>();
            foreach (UdonBehaviour behaviour in Object.FindObjectsOfType<UdonBehaviour>(true))
            {
                if (!behaviour.transform.IsChildOf(vehicleRoot.transform)
                    && UdonSharpEditorUtility.GetUdonSharpBehaviourType(behaviour) == typeof(YakimaTankDebugPanel)
                    && ReferenceEquals(behaviour.GetProgramVariable(nameof(YakimaTankDebugPanel.vehicle)), vehicle))
                {
                    panels.Add(behaviour);
                }
            }

            return panels;
        }

        /// <summary>VRCInstantiate と同じく、複製して全部の UdonBehaviour を登録する。複製しただけでは Udon が動かない。</summary>
        public static GameObject Spawn(GameObject prefab, Vector3 position, Quaternion rotation)
        {
            RequirePlaying();
            GameObject clone = Object.Instantiate(prefab, position, rotation);
            clone.name = prefab.name;
            RegisterAll(clone);
            return clone;
        }

        private static void RegisterAll(GameObject root)
        {
            foreach (UdonBehaviour behaviour in root.GetComponentsInChildren<UdonBehaviour>(true))
            {
                UdonManager.Instance.RegisterUdonBehaviour(behaviour);
            }
        }

        /// <summary>
        /// 作業値を設定アセットに保存する。保存できなければ理由を返し、何も書かない（成功なら null）。
        /// Play を抜けても自動では保存しない。試した値を残すかは利用者が決める。
        /// </summary>
        public static string SaveWorkingValues(YakimaTankSetupSettingsV0_8 working, YakimaTankSetupSettingsV0_8 asset)
        {
            // 保存先の型と設定版を最初に確かめる（RF-01）。未知の版の設定には書かない。
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(asset);
            if (unsupported != null)
            {
                return unsupported;
            }

            Undo.RecordObject(asset, "YakimaTank の作業値を保存");
            YakimaTankRuntimeValues.Copy(working, asset);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssetIfDirty(asset);
            return null;
        }

        private static void RequirePlaying()
        {
            if (!EditorApplication.isPlaying)
            {
                throw new InvalidOperationException("Play 中だけ使えます。");
            }
        }
    }
}
