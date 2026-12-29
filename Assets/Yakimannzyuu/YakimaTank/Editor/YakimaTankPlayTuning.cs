using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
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
        /// <summary>
        /// <see cref="Spawn"/> と <see cref="Respawn"/> で複製した車両の、複製元の Prefab。
        /// 実行中に Prefab から複製した物は Prefab のインスタンスにならず、元を引けないため、ここで控える。
        /// </summary>
        private static readonly ConditionalWeakTable<GameObject, GameObject> SpawnedFrom = new ConditionalWeakTable<GameObject, GameObject>();

        /// <summary>
        /// 車両へ最後に適用した値。画面ごとに持たないのは、別の画面や連携から適用したときに、古い記録を見せないため。
        /// </summary>
        private static readonly ConditionalWeakTable<UdonBehaviour, Dictionary<string, object>> Applied =
            new ConditionalWeakTable<UdonBehaviour, Dictionary<string, object>>();

        /// <summary>
        /// 設定の作業値を、選んだ車両に書いてよいか。よければ null、だめなら理由。
        /// 設定の生成 Prefab にこの設定で生成した記録があり、車両がその Prefab から置いた物（シーンのインスタンスか、ここで複製した物）であること。
        /// 別の設定の車両に書くと、その車両に合わない値（輪の数に頼る値など）が入り、出し直しでは別の Prefab の車両に置き換わる。
        /// </summary>
        public static string TargetProblem(UdonBehaviour vehicle, YakimaTankSetupSettingsV0_8 settings)
        {
            return TargetProblem(vehicle, settings, true, out _);
        }

        private static string PrefabProblem(YakimaTankSetupSettingsV0_8 settings, bool requireAsset, out GameObject prefab)
        {
            prefab = null;
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(settings);
            if (unsupported != null)
            {
                return unsupported;
            }

            prefab = string.IsNullOrEmpty(settings.outputPrefabPath) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath);
            if (prefab == null)
            {
                return $"設定の生成 Prefab（{settings.outputPrefabPath}）がありません。先に生成してください。";
            }

            // 作業用の複製には GUID がない。元の設定を受け取れる入口では必ず元の GUID を照合する。
            if ((requireAsset || EditorUtility.IsPersistent(settings)) && !YakimaTankGenerationPlan.IsAdoptedBy(prefab, settings))
            {
                return $"生成 Prefab（{settings.outputPrefabPath}）に、この設定で生成した記録がありません。この設定で生成し直してください。";
            }

            return null;
        }

        private static string TargetProblem(UdonBehaviour vehicle, YakimaTankSetupSettingsV0_8 settings,
            bool requireAsset, out GameObject prefab)
        {
            string problem = PrefabProblem(settings, requireAsset, out prefab);
            if (problem != null)
            {
                return problem;
            }

            if (vehicle == null || UdonSharpEditorUtility.GetUdonSharpBehaviourType(vehicle) != typeof(YakimaTankVehicle))
            {
                return "対象の車両がありません。";
            }

            GameObject source = SourcePrefab(vehicle.gameObject);
            if (source != prefab)
            {
                string from = source != null ? AssetDatabase.GetAssetPath(source) : "不明";
                return $"対象の車両（{vehicle.gameObject.name}）は、この設定の生成 Prefab（{settings.outputPrefabPath}）の車両ではありません（元：{from}）。車両か設定を選び直してください。";
            }

            return null;
        }

        /// <summary>車両のルートの元の Prefab。ここで複製した物は控えから、シーンのインスタンスはルートが Prefab のインスタンスのルートのときだけ引く。</summary>
        private static GameObject SourcePrefab(GameObject root)
        {
            if (SpawnedFrom.TryGetValue(root, out GameObject spawned))
            {
                return spawned;
            }

            if (PrefabUtility.GetNearestPrefabInstanceRoot(root) != root)
            {
                return null;
            }

            string path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        /// <summary>車両へ最後に適用した値。この Play で適用した記録がなければ null。</summary>
        internal static IReadOnlyDictionary<string, object> AppliedTo(UdonBehaviour vehicle)
        {
            return vehicle != null && Applied.TryGetValue(vehicle, out Dictionary<string, object> values) ? values : null;
        }

        /// <summary>
        /// 作業値を使えない理由（共通の検証の Error）。使えれば null。Play で動かせる項目の Error だけを見る。
        /// 部位や出力先の Error は Play 中に直せず、それで止めると、試した値を保存できないまま Play の終了で失うため。
        /// </summary>
        internal static string ValueProblem(YakimaTankSetupSettingsV0_8 values)
        {
            var names = new HashSet<string>(YakimaTankRuntimeValues.AllNames);
            string[] errors = YakimaTankSetupValidator.Validate(values)
                .Where(diagnostic => diagnostic.Severity == SetupSeverity.Error && names.Contains(diagnostic.Field))
                .Select(diagnostic => $"{YakimaTankFieldLabels.Label(diagnostic.Field)}：{diagnostic.Message}")
                .ToArray();
            return errors.Length == 0 ? null : string.Join("\n", errors);
        }

        /// <summary>値を受ける部品が車両に足りない理由。書ける分だけ書くと、一部の値が入っていないのに適用済みに見える。</summary>
        private static string ReceiverProblem(GameObject root)
        {
            string[] missing = YakimaTankRuntimeValues.MissingReceivers(root).Select(type => type.Name).ToArray();
            return missing.Length == 0 ? null : $"値を受ける部品が {root.name} にありません（{string.Join("・", missing)}）。生成し直してください。";
        }

        /// <summary>
        /// 作業値・設定と車両の対応・値を受ける部品を確かめてから再適用する。合わなければ何も書かずに理由を返す（成功なら null）。
        /// </summary>
        public static string ReapplyFor(YakimaTankSetupSettingsV0_8 settings, UdonBehaviour vehicle, YakimaTankSetupSettingsV0_8 values)
        {
            string problem = TargetProblem(vehicle, settings) ?? TargetProblem(vehicle, values, false, out _) ??
                             ReceiverProblem(vehicle.gameObject) ?? ValueProblem(values);
            if (problem != null)
            {
                return problem;
            }

            ApplyValues(vehicle, values);
            return AppliedTo(vehicle) == null ? "値を書きましたが、" + NotReady : null;
        }

        private const string NotReady = "車両が動き出せる状態になりませんでした。適用できたかは分かりません。Console を確かめてください。";

        /// <summary>
        /// 再適用と同じことを確かめてから、設定の生成 Prefab で出し直す。合わなければ何もせずに理由を返す（成功なら null）。
        /// 置き換えた車両が動き出せないときは、理由と一緒に respawned も返す（前の車両はもうない）。
        /// </summary>
        public static string RespawnFor(YakimaTankSetupSettingsV0_8 settings, UdonBehaviour vehicle, YakimaTankSetupSettingsV0_8 values,
            out GameObject respawned)
        {
            respawned = null;
            string problem = TargetProblem(vehicle, settings, true, out GameObject prefab) ?? TargetProblem(vehicle, values, false, out _) ??
                             ReceiverProblem(prefab) ?? ValueProblem(values);
            if (problem != null)
            {
                return problem;
            }

            respawned = ReplaceVehicle(vehicle.gameObject, prefab, values);
            return AppliedTo(YakimaTankRuntimeValues.FindVehicle(respawned)) == null ? "車両は置き換えましたが、" + NotReady : null;
        }

        public static void Reapply(UdonBehaviour vehicle, YakimaTankSetupSettingsV0_8 values)
        {
            RequirePlaying();
            if (vehicle == null)
            {
                throw new ArgumentNullException(nameof(vehicle), "再適用する車両がありません。");
            }

            string problem = TargetProblem(vehicle, values, false, out _);
            if (problem != null)
            {
                throw new InvalidOperationException(problem);
            }

            ApplyValues(vehicle, values);
        }

        private static void ApplyValues(UdonBehaviour vehicle, YakimaTankSetupSettingsV0_8 values)
        {
            RequirePlaying();

            // 途中で失敗したら「未確認」に見せる。前の記録を残すと、一部だけ書いた車両が前の値のままに見える。
            Applied.Remove(vehicle);
            WriteAll(values, vehicle.gameObject);
            vehicle.SendCustomEvent(nameof(YakimaTankVehicle._ApplySettingsAndReset));

            // 走行の演出は、新しい値を初期の向き・位相 0 から効かせる（基本演出 SPEC の FX-TUN-01）。
            // 出し直し（Respawn）では送らない。新しい複製の演出の Udon は、Start で同じ初期化をする。
            UdonBehaviour effects = YakimaTankRuntimeValues.FindBehaviour(vehicle.gameObject, typeof(YakimaTankVehicleEffects));
            if (effects != null)
            {
                effects.SendCustomEvent(nameof(YakimaTankVehicleEffects._ResetDriveDisplay));
            }

            RememberApplied(vehicle, values);
        }

        /// <summary>適用した値を控える。車両が動き出せないか、書けない部品があったときは控えない（「未確認」に見せる）。</summary>
        private static void RememberApplied(UdonBehaviour vehicle, YakimaTankSetupSettingsV0_8 values)
        {
            if (vehicle.GetProgramVariable(nameof(YakimaTankVehicle.isReady)) is bool ready && ready &&
                !YakimaTankRuntimeValues.MissingReceivers(vehicle.gameObject).Any())
            {
                Applied.Add(vehicle, YakimaTankRuntimeValues.Read(values));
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

            UdonBehaviour vehicle = YakimaTankRuntimeValues.FindVehicle(current);
            GameObject source;
            string problem = ReferenceEquals(current, null)
                ? PrefabProblem(values, false, out source)
                : TargetProblem(vehicle, values, false, out source);
            if (problem != null || source != prefab || (current != null && vehicle.gameObject != current))
            {
                throw new InvalidOperationException(problem ?? "出し直しの対象と生成 Prefab が一致しません。");
            }

            return ReplaceVehicle(current, prefab, values);
        }

        private static GameObject ReplaceVehicle(GameObject current, GameObject prefab, YakimaTankSetupSettingsV0_8 values)
        {
            RequirePlaying();
            Vector3 position = Vector3.zero;
            Quaternion rotation = Quaternion.identity;
            Transform parent = null;
            var panels = new List<UdonBehaviour>();
            var slots = new List<KeyValuePair<UdonBehaviour, int>>();
            if (current != null)
            {
                slots = RegistrySlots(YakimaTankRuntimeValues.FindBehaviour(current, typeof(YakimaTankVehicleSync)), current);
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
            }

            var holder = new GameObject("__YakimaTankRespawn");
            holder.SetActive(false);
            GameObject clone = Object.Instantiate(prefab, position, rotation, holder.transform);
            clone.name = prefab.name;
            RememberSource(clone, prefab);
            RegisterAll(clone);
            UdonBehaviour vehicle = YakimaTankRuntimeValues.FindVehicle(clone);
            WriteAll(values, clone);
            vehicle.SetProgramVariable(nameof(YakimaTankVehicle.applyOnStart), false);
            if (slots.Count != 0)
            {
                CarryRegistryState(current, clone);
            }

            ReplaceInRegistries(slots, YakimaTankRuntimeValues.FindBehaviour(clone, typeof(YakimaTankVehicleSync)));
            if (current != null)
            {
                Object.Destroy(current);
            }

            clone.transform.SetParent(parent, true);
            Object.Destroy(holder);
            vehicle.SendCustomEvent(nameof(YakimaTankVehicle._ApplySettingsAndReset));
            foreach (UdonBehaviour panel in panels)
            {
                panel.SetProgramVariable(nameof(YakimaTankDebugPanel.vehicle), vehicle);
            }

            RememberApplied(vehicle, values);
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

        /// <summary>
        /// 前の車両の同期の Udon が入っている、シーンの車両の一覧の項目（一覧と番号）。前の車両の中の一覧は車両と一緒に消えるので含めない。
        /// 一覧は始まるときにだけ各車両へ自分と番号を知らせるので、出し直しで差し替えないと、一覧は消えた車両を指し、新しい車両は一覧を知らない
        /// （同じ人が持つ車両同士が当たり、全車両リセットは消えた車両を待つ）。
        /// </summary>
        private static List<KeyValuePair<UdonBehaviour, int>> RegistrySlots(UdonBehaviour sync, GameObject vehicleRoot)
        {
            var slots = new List<KeyValuePair<UdonBehaviour, int>>();
            if (sync == null)
            {
                return slots;
            }

            foreach (UdonBehaviour behaviour in Object.FindObjectsOfType<UdonBehaviour>(true))
            {
                if (behaviour.transform.IsChildOf(vehicleRoot.transform)
                    || UdonSharpEditorUtility.GetUdonSharpBehaviourType(behaviour) != typeof(YakimaTankVehicleRegistry)
                    || !(behaviour.GetProgramVariable(nameof(YakimaTankVehicleRegistry.vehicles)) is Array list))
                {
                    continue;
                }

                for (int index = 0; index < list.Length; index++)
                {
                    if (ReferenceEquals(list.GetValue(index), sync))
                    {
                        slots.Add(new KeyValuePair<UdonBehaviour, int>(behaviour, index));
                    }
                }
            }

            return slots;
        }

        /// <summary>
        /// 一覧の同じ番号に新しい車両の同期を入れ、新しい車両に一覧と番号を知らせる（一覧の Start がする <see cref="YakimaTankVehicleSync._SetRegistry"/> と同じ値）。
        /// 新しい車両がまだ始まっていない（非アクティブの）うちに書く。始まるときに、この一覧から当たりを外す相手を選ぶため。
        /// 番号は一覧の中の順番のまま変えない。撃った車両の番号など、ほかの人と同じ番号で車両を指す値があるため。
        /// </summary>
        private static void ReplaceInRegistries(List<KeyValuePair<UdonBehaviour, int>> slots, UdonBehaviour sync)
        {
            if (sync == null || slots.Count == 0)
            {
                return;
            }

            foreach (KeyValuePair<UdonBehaviour, int> slot in slots)
            {
                ((Array)slot.Key.GetProgramVariable(nameof(YakimaTankVehicleRegistry.vehicles))).SetValue(sync, slot.Value);
            }

            sync.SetProgramVariable(nameof(YakimaTankVehicleSync.registry), slots[0].Key);
            sync.SetProgramVariable(nameof(YakimaTankVehicleSync.vehicleIndex), slots[0].Value);
        }

        // 一覧の同じ番号を使うため、番号を 0 に戻すと受付が前の要求を未完了と判定し、他車が次弾を重複と判定する。
        private static void CarryRegistryState(GameObject current, GameObject clone)
        {
            void Copy(Type type, params string[] fields)
            {
                UdonBehaviour before = YakimaTankRuntimeValues.FindBehaviour(current, type);
                UdonBehaviour after = YakimaTankRuntimeValues.FindBehaviour(clone, type);
                foreach (string field in fields)
                {
                    after.SetProgramVariable(field, before.GetProgramVariable(field));
                }
            }

            Copy(typeof(YakimaTankVehicleSync), nameof(YakimaTankVehicleSync.resetRequest), nameof(YakimaTankVehicleSync.resetApplied));
            Copy(typeof(YakimaTankLife), nameof(YakimaTankLife.resetRequest), nameof(YakimaTankLife.resetApplied));
            Copy(typeof(YakimaTankWeaponSync), nameof(YakimaTankWeaponSync.resetRequest), nameof(YakimaTankWeaponSync.resetApplied),
                nameof(YakimaTankWeaponSync.fireNumber), nameof(YakimaTankWeaponSync.lastOwnFire));
            Copy(typeof(YakimaTankSeat), nameof(YakimaTankSeat.resetRequest), nameof(YakimaTankSeat.resetSettled));
        }

        /// <summary>VRCInstantiate と同じく、複製して全部の UdonBehaviour を登録する。複製しただけでは Udon が動かない。</summary>
        public static GameObject Spawn(GameObject prefab, Vector3 position, Quaternion rotation)
        {
            RequirePlaying();
            GameObject clone = Object.Instantiate(prefab, position, rotation);
            clone.name = prefab.name;
            RememberSource(clone, prefab);
            RegisterAll(clone);
            return clone;
        }

        /// <summary>複製した車両の元の Prefab を控える。</summary>
        internal static void RememberSource(GameObject clone, GameObject prefab)
        {
            SpawnedFrom.Add(clone, prefab);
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
            return SaveWorkingValues(working, asset, YakimaTankRuntimeValues.AllNames.ToArray());
        }

        /// <summary>names の項目だけを保存する。ほかの項目は、作業値が古くても今の設定のまま残す。</summary>
        internal static string SaveWorkingValues(YakimaTankSetupSettingsV0_8 working, YakimaTankSetupSettingsV0_8 asset, IReadOnlyCollection<string> names)
        {
            // 保存先の型と設定版を最初に確かめる（RF-01）。未知の版の設定には書かない。
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(asset);
            if (unsupported != null)
            {
                return unsupported;
            }

            // 書いた後の設定の形で検証する。装填の時間と送る間隔のように、書かない項目との組で決まる Error があるため。
            YakimaTankSetupSettingsV0_8 result = Object.Instantiate(asset);
            try
            {
                YakimaTankRuntimeValues.Copy(working, result, names);
                string problem = ValueProblem(result);
                if (problem != null)
                {
                    return problem;
                }
            }
            finally
            {
                Object.DestroyImmediate(result);
            }

            Undo.RecordObject(asset, "YakimaTank の作業値を保存");
            YakimaTankRuntimeValues.Copy(working, asset, names);
            EditorUtility.SetDirty(asset);

            // 保存の後に Undo が確定すると、保存したばかりの設定がまた未保存に見える。
            Undo.FlushUndoRecordObjects();
            AssetDatabase.SaveAssetIfDirty(asset);
            return EditorUtility.IsDirty(asset)
                ? "設定のファイルに書けませんでした。値は設定に入っていますが、まだ未保存です。ファイルが読み取り専用でないか確かめ、Unity の File → Save Project でもう一度保存してください。"
                : null;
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
