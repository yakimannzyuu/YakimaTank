using System;
using System.Collections.Generic;
using System.Linq;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Udon;

namespace Yakimannzyuu.YakimaTank.Editor
{
    public sealed class FieldVehiclePlacementResult
    {
        public bool Succeeded;
        public string Error;

        /// <summary>この呼び出しで新しく置いた車両の台数。</summary>
        public int CreatedCount;

        /// <summary>既存の単体配置の入れ物を枠へ引き継いだ台数。</summary>
        public int AdoptedCount;

        /// <summary>枠の並び（既定では A1、A2、A3、B1、B2、B3）。Vehicles と Panels はこの順に対応する。</summary>
        public readonly List<string> SlotNames = new List<string>();

        public readonly List<GameObject> Vehicles = new List<GameObject>();
        public readonly List<GameObject> Panels = new List<GameObject>();
        public readonly List<string> Changes = new List<string>();

        /// <summary>手で変えた所など、自動で直さずに止めた理由。</summary>
        public readonly List<string> Conflicts = new List<string>();
    }

    /// <summary>
    /// 6 台対戦フィールドの開始位置（#6 F2）へ、同じ生成 Prefab の車両を枠ごとに置く。
    /// 枠は <see cref="YakimaTankFieldLayout.Slots"/> が正本で、入れ物の名前は配置 ID の形
    /// （<c>YakimaTankPlacement_field-a1</c> など）にし、姿勢は毎回配置から合わせる。配置の定数を直せば車両も追随する。
    /// 既存の単体配置（<see cref="YakimaTankScenePlacement.Place"/>）の入れ物は、階層順に空き枠へ引き継ぐ。
    /// オブジェクトと外からの参照は保ち、名前と姿勢だけを枠に合わせる。設定の配置 ID がその入れ物を指していたら、
    /// 設定の側も枠の名前と姿勢へ移すので、単体配置を後から呼んでも車両が増えない。
    /// 車両インスタンスの手の変更・追加物・パネルの不整合・管理外の車両・別 Prefab の車両・枠数を超える既存車両は、
    /// 事前の確かめで見つけて、何も変えずに止める。適用後の確かめで問題が出た場合は変更が残るので、呼び出し側は保存しない。
    /// 巡回ルートの結線は Bot 実装の担当で、ここでは扱わない。
    /// 2 つの設定で両軍を置く <see cref="YakimaTankScenePlacement.PlaceFieldVehicles"/> とは別の入口で、
    /// どちらを正にするかは未決定（2026-12-14 時点）。同じシーンへ両方を続けて呼ぶことは想定していない。フィールド自体の有無と手の変更は見ない
    /// （台数を差し替える試験と単体配置を独立に保つため）。開発ワールドの更新（配線はローカル側）は、
    /// フィールド（<see cref="YakimaTankFieldPlacement.Ensure(Scene)"/>）→ これ → 全車両リセットのパネル →
    /// 一覧の確かめ（<see cref="YakimaTankSceneRegistry.Check"/>）の順に呼ぶ。シーンの保存は呼び出し側が行う。
    /// 失敗したときは Vehicles・Panels・台数に途中までの分が入ることがあるので、Succeeded が false なら使わない。
    /// </summary>
    public static class YakimaTankFieldVehiclePlacement
    {
        private const string UndoName = "YakimaTank のフィールド配置";

        public static string ContainerName(YakimaTankFieldSlot slot)
        {
            return YakimaTankScenePlacement.ContainerName("field-" + slot.Name.ToLowerInvariant());
        }

        public static FieldVehiclePlacementResult Ensure(YakimaTankSetupSettings settings, Scene scene)
        {
            return Ensure(settings, scene, YakimaTankFieldLayout.CreateDefault());
        }

        /// <summary>枠の並びを差し替える入口。台数を 6 に固定しないことを試験で確かめるために分けてある。</summary>
        internal static FieldVehiclePlacementResult Ensure(YakimaTankSetupSettings settings, Scene scene, YakimaTankFieldLayout layout)
        {
            var result = new FieldVehiclePlacementResult();
            if (settings == null)
            {
                result.Error = "設定がありません。";
                return result;
            }

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath);
            if (prefab == null)
            {
                result.Error = $"生成 Prefab がありません（{settings.outputPrefabPath}）。先に生成してください。";
                return result;
            }

            if (!scene.IsValid() || !scene.isLoaded)
            {
                result.Error = "シーンが読み込まれていません。";
                return result;
            }

            if (layout == null || layout.Slots.Count == 0)
            {
                result.Error = "フィールドの開始位置（枠）がありません。";
                return result;
            }

            GameObject panelPrefab = YakimaTankDebugPanelPlacement.LoadPrefab();
            if (panelPrefab == null || !YakimaTankDebugPanelPlacement.IsPanel(panelPrefab))
            {
                result.Error = "デバッグ UI の Prefab がありません: " + YakimaTankDebugPanelPlacement.PrefabPath;
                return result;
            }

            if (!CheckVehicleWiring(prefab, $"生成 Prefab（{settings.outputPrefabPath}）", result.Conflicts))
            {
                result.Error = "生成 Prefab の車両の結線が合っていません。先に生成し直してください。";
                return result;
            }

            if (!YakimaTankBounds.TryGetLocalBounds(prefab.transform, prefab.transform, out Bounds bounds))
            {
                result.Error = "生成 Prefab にメッシュがないので、大きさが分かりません。";
                return result;
            }

            if (!YakimaTankFieldPlacement.TryGetPose(scene, out Vector3 origin, out Quaternion fieldRotation, out string poseError))
            {
                result.Error = poseError;
                return result;
            }

            float height = -YakimaTankScenePlacement.WheelBottom(prefab, bounds) + YakimaTankScenePlacement.FloorGap;
            List<SlotPlan> plans = PlanSlots(layout, origin, fieldRotation, height, result.Conflicts);

            List<GameObject> roots = scene.GetRootGameObjects().Where(g => g.name == YakimaTankScenePlacement.RootName).ToList();
            if (roots.Count > 1)
            {
                result.Conflicts.Add($"管理用のルート {YakimaTankScenePlacement.RootName} が {roots.Count} 個あります。1 つにしてください。");
            }

            Transform managed = roots.FirstOrDefault()?.transform;
            if (managed != null && !managed.gameObject.activeInHierarchy)
            {
                result.Conflicts.Add("管理用のルートが非表示になっています。");
            }

            if (managed != null && (managed.lossyScale - Vector3.one).sqrMagnitude >
                YakimaTankScenePlacement.PositionTolerance * YakimaTankScenePlacement.PositionTolerance)
            {
                result.Conflicts.Add($"管理用のルートの大きさ {managed.lossyScale} が 1 倍ではありません。");
            }

            List<YakimaTankVehicleRegistry> registries = YakimaTankSceneRegistry.FindRegistries(scene);
            if (registries.Count > 1)
            {
                result.Conflicts.Add("シーンの車両の一覧が 2 個以上あります。1 つにしてください。");
            }
            else if (registries.Count == 1 && !registries[0].gameObject.activeInHierarchy)
            {
                result.Conflicts.Add("シーンの車両の一覧が非表示になっています。");
            }

            List<YakimaTankResetController> controllers = YakimaTankSceneRegistry.FindResetControllers(scene);
            if (controllers.Count > 1)
            {
                result.Conflicts.Add("全車両リセットの受付が 2 個以上あります。1 つにしてください。");
            }
            else if (controllers.Count == 1)
            {
                YakimaTankResetController controller = controllers[0];
                if (!controller.gameObject.activeInHierarchy || controller.statusText == null ||
                    controller.readyFace == null || controller.busyFace == null || controller.GetComponent<Collider>() == null)
                {
                    result.Conflicts.Add("全車両リセットの受付の表示か当たり判定が欠けているか、非表示になっています。");
                }
            }

            List<Transform> legacy = CollectContainers(managed, plans, result.Conflicts);
            AssignLegacy(plans, legacy, result.Conflicts);
            foreach (SlotPlan plan in plans.Where(p => p.Container != null))
            {
                if (!plan.Container.gameObject.activeInHierarchy)
                {
                    result.Conflicts.Add($"{plan.Container.name} が非表示になっています。");
                }

                YakimaTankScenePlacement.CheckContainer(plan.Container, prefab, result.Conflicts);
                plan.Instance = YakimaTankScenePlacement.FindVehicleInstance(plan.Container, prefab);
                if (plan.Instance != null && !plan.Instance.activeInHierarchy)
                {
                    result.Conflicts.Add($"{plan.Container.name} の車両が非表示になっています。");
                }

                if (plan.Instance != null)
                {
                    CheckVehicleWiring(plan.Instance, plan.Container.name + " の車両", result.Conflicts);
                    CheckPanel(plan, panelPrefab, result.Conflicts);
                }
            }

            CheckSceneVehicles(scene, managed, plans, result.Conflicts);
            CheckSettingsPlacement(settings, plans, result.Conflicts);

            if (result.Conflicts.Count > 0)
            {
                result.Error = "シーンが自動の管理と食い違っています。変えずに止めました。";
                return result;
            }

            Apply(settings, scene, prefab, managed, plans, result);
            if (result.Conflicts.Count > 0)
            {
                result.Error = "フィールド配置の後の確かめで問題が出ました。";
                return result;
            }

            result.Succeeded = true;
            return result;
        }

        private sealed class SlotPlan
        {
            public YakimaTankFieldSlot Slot;
            public string ContainerName;
            public Vector3 Position;
            public Quaternion Rotation;
            public Transform Container;
            public GameObject Instance;
            public bool Adopted;
            public bool Created;
        }

        private static List<SlotPlan> PlanSlots(YakimaTankFieldLayout layout, Vector3 origin, Quaternion fieldRotation, float height,
            List<string> conflicts)
        {
            var plans = new List<SlotPlan>();
            var seen = new HashSet<string>();
            foreach (YakimaTankFieldSlot slot in layout.Slots)
            {
                // 入れ物の名前は小文字化するので、重なりは入れ物名で見る（A1 と a1 が同じ入れ物になる）。
                if (slot == null || string.IsNullOrEmpty(slot.Name) || !seen.Add(ContainerName(slot)))
                {
                    conflicts.Add($"フィールドの枠の名前 {slot?.Name} が空か、入れ物の名前が重なっています。");
                    continue;
                }

                plans.Add(new SlotPlan
                {
                    Slot = slot,
                    ContainerName = ContainerName(slot),
                    Position = origin + fieldRotation * new Vector3(slot.Position.x, height, slot.Position.y),
                    Rotation = fieldRotation * Quaternion.Euler(0f, slot.Yaw, 0f)
                });
            }

            foreach (IGrouping<Vector2, YakimaTankFieldSlot> duplicate in layout.Slots.Where(s => s != null).GroupBy(s => s.Position).Where(g => g.Count() > 1))
            {
                conflicts.Add($"フィールドの枠 {string.Join(", ", duplicate.Select(s => s.Name))} の開始位置が重なっています。");
            }

            return plans;
        }

        /// <summary>
        /// 管理用のルートの下の配置の入れ物を、枠の入れ物と単体配置の入れ物（引き継ぎ候補）に分ける。
        /// 枠の入れ物が重なっていたら競合にする。単体配置の入れ物の名前が重なっていたら、どれを引き継ぐか決められないので競合にする。
        /// </summary>
        private static List<Transform> CollectContainers(Transform managed, List<SlotPlan> plans, List<string> conflicts)
        {
            var legacy = new List<Transform>();
            if (managed == null)
            {
                return legacy;
            }

            Dictionary<string, SlotPlan> byName = plans.ToDictionary(p => p.ContainerName);
            foreach (Transform child in managed)
            {
                if (!child.name.StartsWith(YakimaTankScenePlacement.PlacementPrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                if (byName.TryGetValue(child.name, out SlotPlan plan))
                {
                    if (plan.Container != null)
                    {
                        conflicts.Add($"枠 {plan.Slot.Name} の入れ物 {child.name} が 2 個以上あります。");
                    }
                    else
                    {
                        plan.Container = child;
                    }
                }
                else
                {
                    legacy.Add(child);
                }
            }

            foreach (IGrouping<string, Transform> duplicate in legacy.GroupBy(t => t.name).Where(g => g.Count() > 1))
            {
                conflicts.Add($"配置の入れ物 {duplicate.Key} が {duplicate.Count()} 個あります。1 つにしてください。");
            }

            return legacy;
        }

        /// <summary>単体配置の入れ物を階層順に空き枠へ割り当てる。枠より多ければ、黙って割り当てずに競合にする。</summary>
        private static void AssignLegacy(List<SlotPlan> plans, List<Transform> legacy, List<string> conflicts)
        {
            List<SlotPlan> empty = plans.Where(p => p.Container == null).ToList();
            if (legacy.Count > empty.Count)
            {
                conflicts.Add($"既存の配置の入れ物が {legacy.Count} 個あり、空き枠 {empty.Count} 個より多いので、どれをどの枠にするか決められません: " +
                              string.Join(", ", legacy.Select(t => t.name)));
                return;
            }

            for (int i = 0; i < legacy.Count; i++)
            {
                empty[i].Container = legacy[i];
                empty[i].Adopted = true;
            }
        }

        /// <summary>
        /// シーンの車両がすべて、枠か引き継ぎ候補の入れ物の中の同じ Prefab の車両か。
        /// 管理の外の車両と、入れ物の中でも車両インスタンスの外にある同期は、黙って一覧へ入れずに競合にする。
        /// </summary>
        private static void CheckSceneVehicles(Scene scene, Transform managed, List<SlotPlan> plans, List<string> conflicts)
        {
            foreach (YakimaTankVehicleSync sync in YakimaTankSceneRegistry.FindVehicles(scene))
            {
                if (!plans.Any(p => p.Instance != null && sync.transform.IsChildOf(p.Instance.transform)))
                {
                    string where = managed != null && sync.transform.IsChildOf(managed) ? "管理用のルートの下" : "管理の外";
                    conflicts.Add($"{where}に、枠へ割り当てられない車両があります: {PathOf(sync.transform)}" +
                                  "（別の Prefab の車両か、入れ物の外に置かれた車両です）。");
                }
            }

            // 同期の Udon だけが消えた車両も、管理外の車両として見つける。
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (UdonBehaviour behaviour in root.GetComponentsInChildren<UdonBehaviour>(true))
                {
                    if (UdonSharpEditorUtility.GetUdonSharpBehaviourType(behaviour) != typeof(YakimaTankVehicle) ||
                        plans.Any(p => p.Instance != null && behaviour.transform.IsChildOf(p.Instance.transform)))
                    {
                        continue;
                    }

                    string where = managed != null && behaviour.transform.IsChildOf(managed) ? "管理用のルートの下" : "管理の外";
                    conflicts.Add($"{where}に、枠へ割り当てられない車両があります: {PathOf(behaviour.transform)}" +
                                  "（同期の Udon がないか、入れ物の外に置かれた車両です）。");
                }
            }
        }

        /// <summary>車両と同期の Udon が 1 個ずつあり、同期が自分の車体を指しているか。適用後の確かめで初めて出ないよう事前に見る。</summary>
        private static bool CheckVehicleWiring(GameObject root, string label, List<string> conflicts)
        {
            List<UdonBehaviour> vehicles = BehavioursOf(root, typeof(YakimaTankVehicle));
            List<UdonBehaviour> syncs = BehavioursOf(root, typeof(YakimaTankVehicleSync));
            if (vehicles.Count != 1 || syncs.Count != 1)
            {
                conflicts.Add($"{label} の車両の Udon が {vehicles.Count} 個、同期の Udon が {syncs.Count} 個あります（各 1 個のはずです）。");
                return false;
            }

            var sync = (YakimaTankVehicleSync)UdonSharpEditorUtility.GetProxyBehaviour(syncs[0]);
            if (sync.vehicle == null || sync.vehicle.body == null || !sync.vehicle.transform.IsChildOf(sync.transform))
            {
                conflicts.Add($"{label} の同期が、自分の車体を指していません。");
                return false;
            }

            return true;
        }

        private static List<UdonBehaviour> BehavioursOf(GameObject root, System.Type type)
        {
            return root.GetComponentsInChildren<UdonBehaviour>(true)
                .Where(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == type).ToList();
        }

        /// <summary>
        /// 既存のパネル自体の手の変更。指す車両と置き場所（入れ物の中での位置）は配置が決めるものとして許し、
        /// 大きさ・非表示・追加物・ほかの上書きを見つける。
        /// </summary>
        private static void CheckPanel(SlotPlan plan, GameObject panelPrefab, List<string> conflicts)
        {
            GameObject panel = plan.Container.Cast<Transform>().Select(c => c.gameObject)
                .FirstOrDefault(g => YakimaTankDebugPanelPlacement.IsPanel(g));
            if (panel == null)
            {
                return;
            }

            if (!panel.activeInHierarchy)
            {
                conflicts.Add($"{plan.Container.name} のデバッグ UI が非表示になっています。");
            }

            if ((panel.transform.localScale - panelPrefab.transform.localScale).sqrMagnitude >
                YakimaTankScenePlacement.PositionTolerance * YakimaTankScenePlacement.PositionTolerance)
            {
                conflicts.Add($"{plan.Container.name} のデバッグ UI の大きさが変わっています。");
            }

            foreach (var added in PrefabUtility.GetAddedComponents(panel))
            {
                conflicts.Add($"{plan.Container.name} のデバッグ UI に足したコンポーネントがあります: {added.instanceComponent.GetType().Name}");
            }

            foreach (var added in PrefabUtility.GetAddedGameObjects(panel))
            {
                conflicts.Add($"{plan.Container.name} のデバッグ UI に足したオブジェクトがあります: {added.instanceGameObject.name}");
            }

            foreach (var removed in PrefabUtility.GetRemovedComponents(panel))
            {
                conflicts.Add($"{plan.Container.name} のデバッグ UI から消したコンポーネントがあります: {removed.assetComponent.GetType().Name}");
            }

            foreach (var removed in PrefabUtility.GetRemovedGameObjects(panel))
            {
                conflicts.Add($"{plan.Container.name} のデバッグ UI から消したオブジェクトがあります: {removed.assetGameObject.name}");
            }

            UdonBehaviour panelUdon = YakimaTankRuntimeValues.FindBehaviour(panel, typeof(YakimaTankDebugPanel));
            Object panelProxy = panelUdon == null ? null : UdonSharpEditorUtility.GetProxyBehaviour(panelUdon);
            foreach (var modification in PrefabUtility.GetObjectOverrides(panel, false))
            {
                if (modification.instanceObject == panel.transform || modification.instanceObject == panelUdon ||
                    modification.instanceObject == panelProxy)
                {
                    continue;
                }

                conflicts.Add($"{plan.Container.name} のデバッグ UI に手で変えた所があります: {modification.instanceObject.name}");
            }
        }

        /// <summary>
        /// 設定の配置 ID が指す入れ物がシーンにない場合は欠損として止める。そのまま置くと、後から単体配置を呼んだときに
        /// 設定の位置へもう 1 台置いてしまう。配置 ID が空の場合は、適用時に最初の枠へ結び付ける。
        /// </summary>
        private static void CheckSettingsPlacement(YakimaTankSetupSettings settings, List<SlotPlan> plans, List<string> conflicts)
        {
            if (string.IsNullOrEmpty(settings.placementId))
            {
                return;
            }

            string containerName = YakimaTankScenePlacement.ContainerName(settings.placementId);
            if (!plans.Any(p => p.ContainerName == containerName || (p.Container != null && p.Container.name == containerName)))
            {
                conflicts.Add($"設定の配置 ID {settings.placementId} の入れ物がシーンにありません。" +
                              "消したのであれば、設定の配置 ID を空にしてから更新してください。");
            }
        }

        private static void Apply(YakimaTankSetupSettings settings, Scene scene, GameObject prefab, Transform managed,
            List<SlotPlan> plans, FieldVehiclePlacementResult result)
        {
            if (managed == null)
            {
                GameObject created = YakimaTankSetupService.CreateInScene(scene, YakimaTankScenePlacement.RootName);
                Undo.RegisterCreatedObjectUndo(created, UndoName);
                managed = created.transform;
                result.Changes.Add("管理用のルートを作った: " + YakimaTankScenePlacement.RootName);
            }

            string settingsContainer = string.IsNullOrEmpty(settings.placementId)
                ? null
                : YakimaTankScenePlacement.ContainerName(settings.placementId);
            SlotPlan settingsPlan = null;

            for (int i = 0; i < plans.Count; i++)
            {
                SlotPlan plan = plans[i];
                result.SlotNames.Add(plan.Slot.Name);
                if (plan.Container == null)
                {
                    GameObject holder = YakimaTankSetupService.CreateInScene(scene, plan.ContainerName);
                    Undo.RegisterCreatedObjectUndo(holder, UndoName);
                    holder.transform.SetParent(managed, false);
                    plan.Container = holder.transform;

                    var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                    Undo.RegisterCreatedObjectUndo(instance, UndoName);
                    instance.transform.SetParent(plan.Container, false);
                    instance.transform.localPosition = Vector3.zero;
                    instance.transform.localRotation = Quaternion.identity;
                    plan.Instance = instance;
                    plan.Created = true;
                    result.CreatedCount++;
                    result.Changes.Add($"車両を置いた: {plan.Slot.Name}（{plan.Slot.Team}） {YakimaTankScenePlacement.RootName}/{plan.ContainerName}/{instance.name}");
                }
                else if (plan.Adopted)
                {
                    result.AdoptedCount++;
                    result.Changes.Add($"既存の配置を引き継いだ: {plan.Container.name} → {plan.ContainerName}（{plan.Slot.Name}・{plan.Slot.Team}）");
                }

                if (settingsContainer != null && (plan.Container.name == settingsContainer || plan.ContainerName == settingsContainer))
                {
                    settingsPlan = plan;
                }

                if (plan.Container.name != plan.ContainerName)
                {
                    Undo.RecordObject(plan.Container.gameObject, UndoName);
                    plan.Container.name = plan.ContainerName;
                }

                if (Vector3.Distance(plan.Container.position, plan.Position) > YakimaTankScenePlacement.PositionTolerance ||
                    Quaternion.Angle(plan.Container.rotation, plan.Rotation) > YakimaTankScenePlacement.AngleTolerance)
                {
                    Undo.RecordObject(plan.Container, UndoName);
                    plan.Container.SetPositionAndRotation(plan.Position, plan.Rotation);
                    if (!plan.Adopted && !plan.Created)
                    {
                        result.Changes.Add($"開始姿勢を配置に合わせた: {plan.Slot.Name} {plan.Position}");
                    }
                }

                // 一覧の順は階層順で決まるので、入れ物を枠順に並べる。ほかの管理物（フィールド・一覧・パネル）は後ろへ回る。
                if (plan.Container.GetSiblingIndex() != i)
                {
                    Undo.RecordObject(managed, UndoName);
                    plan.Container.SetSiblingIndex(i);
                    result.Changes.Add($"入れ物の順を枠順に合わせた: {plan.Slot.Name}");
                }

                result.Vehicles.Add(plan.Instance);
            }

            foreach (SlotPlan plan in plans)
            {
                PanelPlacementResult panel = YakimaTankDebugPanelPlacement.EnsurePanel(
                    new PlacementResult { Succeeded = true, Instance = plan.Instance });
                if (!panel.Succeeded)
                {
                    result.Conflicts.Add($"デバッグ UI を置けませんでした（{plan.Slot.Name}）: {panel.Error}");
                    result.Panels.Add(null);
                    continue;
                }

                if (panel.Created)
                {
                    result.Changes.Add($"デバッグ UI を置いた: {plan.Slot.Name} {panel.Panel.name}");
                }

                result.Panels.Add(panel.Panel);
            }

            // 配置 ID が空の設定は最初の枠へ結び付ける。結び付けないと、後から単体配置を呼んだときに 7 台目が増える。
            MoveSettingsPlacement(settings, settingsPlan ?? plans[0], result);

            result.Changes.AddRange(YakimaTankSceneRegistry.Update(scene));
            RewireResetController(scene, result);

            List<string> problems = YakimaTankSceneRegistry.Check(scene);
            List<YakimaTankVehicleSync> listed = YakimaTankSceneRegistry.FindVehicles(scene);
            List<YakimaTankVehicleSync> expected = plans.Select(p =>
                (YakimaTankVehicleSync)UdonSharpEditorUtility.GetProxyBehaviour(
                    YakimaTankRuntimeValues.FindBehaviour(p.Instance, typeof(YakimaTankVehicleSync)))).ToList();
            if (!listed.SequenceEqual(expected))
            {
                problems.Add("シーンの車両の一覧の順が、枠の順（" + string.Join(", ", result.SlotNames) + "）と違います。");
            }

            result.Conflicts.AddRange(problems);
            if (result.Changes.Count == 0)
            {
                result.Changes.Add($"変更なし（{plans.Count} 台が配置どおりに置かれている）");
            }
            else
            {
                EditorSceneManager.MarkSceneDirty(scene);
            }
        }

        /// <summary>
        /// 一覧を作り直したときに、全車両リセットの受付が古い一覧を指したままにならないよう入れ直す
        /// （リセットパネルの配置と同じ扱い。ここで直さないと、後の確かめで止まって再実行しても直らない）。
        /// </summary>
        private static void RewireResetController(Scene scene, FieldVehiclePlacementResult result)
        {
            YakimaTankResetController controller = YakimaTankSceneRegistry.FindResetControllers(scene).FirstOrDefault();
            YakimaTankVehicleRegistry registry = YakimaTankSceneRegistry.FindRegistries(scene).FirstOrDefault();
            if (controller == null || registry == null || controller.registry == registry)
            {
                return;
            }

            Undo.RecordObject(controller, UndoName);
            controller.registry = registry;
            UdonSharpEditorUtility.CopyProxyToUdon(controller);
            EditorUtility.SetDirty(controller);
            EditorUtility.SetDirty(UdonSharpEditorUtility.GetBackingUdonBehaviour(controller));
            result.Changes.Add("全車両リセットの受付に、シーンの車両の一覧を入れた");
        }

        /// <summary>
        /// 設定の単体配置が引き継いだ（または枠の）入れ物を指していたら、設定の配置 ID と姿勢を枠へ移す。
        /// 移さないと、単体配置を後から呼んだときに同じ車両をもう 1 台置いてしまう。
        /// </summary>
        private static void MoveSettingsPlacement(YakimaTankSetupSettings settings, SlotPlan plan, FieldVehiclePlacementResult result)
        {
            string placementId = "field-" + plan.Slot.Name.ToLowerInvariant();
            if (settings.placementId == placementId && settings.hasPlacement &&
                Vector3.Distance(settings.placementPosition, plan.Position) <= YakimaTankScenePlacement.PositionTolerance &&
                Quaternion.Angle(Quaternion.Euler(settings.placementRotation), plan.Rotation) <= YakimaTankScenePlacement.AngleTolerance)
            {
                return;
            }

            Undo.RecordObject(settings, UndoName);
            settings.placementId = placementId;
            settings.hasPlacement = true;
            settings.placementPosition = plan.Position;
            settings.placementRotation = plan.Rotation.eulerAngles;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
            result.Changes.Add($"設定の配置を枠へ移した: {placementId}（単体配置を呼んでも車両は増えない）");
        }

        private static string PathOf(Transform node)
        {
            var names = new List<string>();
            for (Transform current = node; current != null; current = current.parent)
            {
                names.Insert(0, current.name);
            }

            return string.Join("/", names);
        }
    }
}
