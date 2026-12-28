using System;
using System.Collections.Generic;
using System.Linq;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDKBase;
using VRC.Udon;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor
{
    public sealed class PlacementResult
    {
        public bool Succeeded;
        public string Error;
        public string PlacementId;

        /// <summary>この呼び出しで車両を置いた（false なら前からあった車両をそのまま使った）。</summary>
        public bool Created;

        public Vector3 Position;
        public Vector3 Rotation;
        public GameObject Instance;

        // シーンの検証・保存が失敗した場合に、設定だけが新しい位置になるのを防ぐ。
        internal Action PendingFieldSettings;
        public void CommitFieldSettings()
        {
            PendingFieldSettings?.Invoke();
            PendingFieldSettings = null;
        }
        public readonly List<string> Changes = new List<string>();

        /// <summary>手で変えた所など、自動で直さずに止めた理由。</summary>
        public readonly List<string> Conflicts = new List<string>();

        /// <summary>
        /// フィールドの配置が成功したときの、配置枠と車両の対応（枠の順）。Bot の行の結線に渡す（<see cref="YakimaTankBotPanelPlacement"/>）。
        /// 単体の配置では空。枠のない車両のチームは推測しない。
        /// </summary>
        public readonly List<YakimaTankFieldVehicleInfo> FieldVehicles = new List<YakimaTankFieldVehicleInfo>();
    }

    /// <summary>配置枠 1 つと、そこに置いた車両の対応。</summary>
    public sealed class YakimaTankFieldVehicleInfo
    {
        public string PlacementId;
        public string SlotName;

        /// <summary><see cref="YakimaTankBotModeSettings"/> の Team…。</summary>
        public int TeamId = YakimaTankBotModeSettings.TeamUnknown;

        /// <summary>パネルに出す車両の名前（生成 Prefab の名前）。</summary>
        public string DisplayName;

        public YakimaTankVehicleSync VehicleSync;

        /// <summary>Bot の巡回の経路（ワールドの位置）と、周回路の始まりの番号（<see cref="YakimaTankFieldPatrol"/>）。</summary>
        public Vector3[] PatrolRoute = new Vector3[0];

        public int PatrolLoopStart;
    }

    /// <summary>
    /// 生成 Prefab をシーンに置く。管理用のルートの下に、配置 ID ごとの入れ物を 1 つ作り、その中に 1 台だけ置く。
    /// 2 回目以降は配置 ID で同じ車両を探し、手で変えた所があれば直さずに止める。シーンの保存は呼び出し側が行う。
    /// </summary>
    public static class YakimaTankScenePlacement
    {
        public const string RootName = "YakimaTank_Automation";
        public const string PlacementPrefix = "YakimaTankPlacement_";

        /// <summary>置き始めた後の失敗に付ける案内。元に戻さないので、保存すると作りかけが残る。</summary>
        internal const string LeftoverNote = "変更がシーンに残っていることがあります。保存せずに、シーンを開き直してください。";

        /// <summary>Spawn から車両の前端までの余白（m）。来た人の目の前で、重ならない距離。</summary>
        public const float SpawnMargin = 3f;

        internal const float PositionTolerance = 0.001f;

        /// <summary>転輪の下端と床の上面の隙間（m）。</summary>
        private const float FloorGap = 0.05f;
        internal const float AngleTolerance = 0.01f;
        private const float ScaleTolerance = 0.001f;
        private const int PlacementAttempts = 6;

        /// <summary>車両の下の床の高さの違いの上限（m）。段差や台の上に置かないため。</summary>
        private const float MaxFloorStep = 0.3f;

        /// <summary>
        /// 床を探し始める、Spawn からの高さ（m）。これより高い面は、天井・屋根・上の階とみなして床にしない。
        /// 高い所から探すと、屋内では屋根の上面に先に当たり、屋根の上に置いてしまう。
        /// </summary>
        private const float FloorSearchAbove = 2f;

        private const float FloorSearchBelow = 150f;

        private const string UdonSharpPrefabLinkPath = "serializationData.Prefab";
        private const string SyncMethodPath = "_syncMethod";

        public static string ContainerName(string placementId)
        {
            return PlacementPrefix + placementId;
        }

        public static PlacementResult Place(YakimaTankSetupSettingsV0_8 settings, Scene scene)
        {
            var result = new PlacementResult();
            if (settings == null)
            {
                result.Error = "設定がありません。";
                return result;
            }

            // 型と設定版を最初に確かめる（RF-01）。未知の版では配置 ID・開始姿勢を設定にもシーンにも書かない。
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(settings);
            if (unsupported != null)
            {
                result.Error = unsupported;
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

            string formatProblem = YakimaTankSceneRegistry.SyncFormatProblem(prefab);
            if (formatProblem != null)
            {
                result.Conflicts.Add(formatProblem);
                result.Error = "生成 Prefab の同期形式が合わないので、変えずに止めました。";
                return result;
            }

            // シーン内に旧形式の車両が残っている場合も、混在を避けて止める。
            foreach (YakimaTankVehicleSync existing in YakimaTankSceneRegistry.FindVehicles(scene))
            {
                string existingProblem = YakimaTankSceneRegistry.SyncFormatProblem(existing.gameObject);
                if (existingProblem != null)
                {
                    result.Conflicts.Add(existingProblem);
                }
            }

            // ここでは戻らず、下の既存の配置の確かめまで理由を集める（書き込みはその後）。
            // 配置インスタンスの値の問題は、手で消したオブジェクトなど手の変更の結果として出ることが多く、元の理由も示すため。
            bool formatConflict = result.Conflicts.Count > 0;

            List<GameObject> roots = scene.GetRootGameObjects().Where(g => g.name == RootName).ToList();
            if (roots.Count > 1)
            {
                result.Conflicts.Add($"管理用のルート {RootName} が {roots.Count} 個あります。1 つにしてください。");
                result.Error = "シーンが自動の管理と食い違っています。";
                return result;
            }

            GameObject managed = roots.FirstOrDefault();
            Transform container = null;
            if (managed != null && !string.IsNullOrEmpty(settings.placementId))
            {
                List<Transform> matches = managed.transform.Cast<Transform>().Where(t => t.name == ContainerName(settings.placementId)).ToList();
                if (matches.Count > 1)
                {
                    result.Conflicts.Add($"配置 ID {settings.placementId} の入れ物が {matches.Count} 個あります。");
                }

                container = matches.FirstOrDefault();
            }

            if (container != null)
            {
                CheckExisting(container, prefab, settings.hasPlacement, settings.placementPosition, settings.placementRotation, result.Conflicts);
            }

            if (result.Conflicts.Count > 0)
            {
                result.Error = formatConflict
                    ? "シーン内の車両の同期形式か値が合わないので、変えずに止めました。"
                    : "シーンが自動の管理と食い違っています。変えずに止めました。";
                return result;
            }

            result.PlacementId = settings.placementId;
            if (container != null)
            {
                result.Instance = FindVehicleInstance(container, prefab);
                result.Position = container.position;
                result.Rotation = container.eulerAngles;
                result.Changes.Add("変更なし（同じ配置 ID の車両がある。生成 Prefab の変更はインスタンスに自動で入る）");
                return FinishSingle(scene, result);
            }

            if (!settings.hasPlacement)
            {
                if (!TryFindFirstPose(prefab, scene, out Vector3 position, out Quaternion rotation, out string error))
                {
                    result.Error = error;
                    return result;
                }

                Undo.RecordObject(settings, "YakimaTank の配置");
                settings.placementPosition = position;
                settings.placementRotation = rotation.eulerAngles;
                settings.hasPlacement = true;
                result.Changes.Add($"初回の位置を決めて設定に保存した: {position}");
            }

            if (string.IsNullOrEmpty(settings.placementId))
            {
                Undo.RecordObject(settings, "YakimaTank の配置");
                settings.placementId = Guid.NewGuid().ToString("N");
                result.Changes.Add("配置 ID を作って設定に保存した: " + settings.placementId);
            }

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
            result.PlacementId = settings.placementId;

            if (managed == null)
            {
                managed = YakimaTankSetupService.CreateInScene(scene, RootName);
                Undo.RegisterCreatedObjectUndo(managed, "YakimaTank の配置");
                result.Changes.Add("管理用のルートを作った: " + RootName);
            }

            var instance = InstantiateVehicle(scene, managed, prefab, settings.placementId, settings.placementPosition, Quaternion.Euler(settings.placementRotation));
            Transform holder = instance.transform.parent;
            result.Changes.Add($"車両を置いた: {RootName}/{holder.name}/{instance.name}");
            result.Created = true;
            result.Instance = instance;
            result.Position = settings.placementPosition;
            result.Rotation = settings.placementRotation;
            return FinishSingle(scene, result);
        }

        /// <summary>単体配置の終わり。一覧を作り直し、共通の完了の確かめを通ったときだけ成功にする。</summary>
        private static PlacementResult FinishSingle(Scene scene, PlacementResult result)
        {
            RebuildRegistry(scene, result);
            result.Succeeded = ConfirmPlaced(scene, result);
            return result;
        }

        /// <summary>
        /// 配置のたびにシーンの車両の一覧を作り直し（同じなら書かない。手で置いた車両も入る）、各車両に開始姿勢を記録し、型の古い車両の Network ID を外す。
        /// 前からある車両にも、置き直さずに開始姿勢が付く。一覧を作り直すと受付が古い一覧を指したままになるので、受付の参照も入れ直す。
        /// </summary>
        private static void RebuildRegistry(Scene scene, PlacementResult result)
        {
            result.Changes.AddRange(YakimaTankSceneRegistry.Update(scene));
            RewireResetController(scene, result);
        }

        /// <summary>
        /// 単体・複数配置の共通の完了の確かめ。一覧・開始姿勢・同期形式・全車両リセットの受付に問題が残れば、エラーを入れて false を返す。
        /// 一覧の作り直しでは直らない問題（一覧や受付が 2 個・受付の表示の欠けなど）を成功として返さないため。
        /// 変更はシーンに残るので、呼び出し側は保存しない。
        /// </summary>
        private static bool ConfirmPlaced(Scene scene, PlacementResult result)
        {
            List<string> problems = YakimaTankSceneRegistry.Check(scene);
            if (problems.Count == 0)
            {
                return true;
            }

            result.Error = "配置の後の確かめで問題が出ました。" + LeftoverNote + ": " + string.Join(" / ", problems);
            return false;
        }

        private static GameObject InstantiateVehicle(Scene scene, GameObject managed, GameObject prefab, string id,
            Vector3 position, Quaternion rotation)
        {
            GameObject holder = YakimaTankSetupService.CreateInScene(scene, ContainerName(id));
            Undo.RegisterCreatedObjectUndo(holder, "YakimaTank の配置");
            holder.transform.SetParent(managed.transform, false);
            holder.transform.SetPositionAndRotation(position, rotation);

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            Undo.RegisterCreatedObjectUndo(instance, "YakimaTank の配置");
            instance.transform.SetParent(holder.transform, false);
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            EditorSceneManager.MarkSceneDirty(scene);

            return instance;
        }

        private sealed class FieldVehicle
        {
            public YakimaTankSetupSettingsV0_8 Owner;
            public GameObject Prefab;
            public string Id;
            public string SlotName;
            public int TeamId;
            public Vector3[] PatrolRoute;
            public int PatrolLoopStart;
            public Transform Holder;
            public GameObject Instance;
            public Vector3 Position;
            public Quaternion Rotation;
        }

        /// <summary>
        /// 6 台配置の入口（#6 F2）。各チームの先頭車の配置 ID を維持して配置する。
        /// シーンの保存成功後に結果の CommitFieldSettings を呼ぶ。
        /// 手の変更・追加物・パネルの不整合・非表示・管理外の車両・別 Prefab・枠の重複・対応枠のない入れ物は、
        /// 事前の確かめで見つけて何も変えずに止める。適用後の確かめで問題が出た場合は変更が残るので、
        /// 呼び出し側は保存しない。Bot の巡回の経路も枠ごとに決めて、結果の対応情報に入れる（部品へ入れるのは Bot の行の担当）。
        /// 開発ワールドの更新（配線はローカル側）は、フィールド（<see cref="YakimaTankFieldPlacement.Ensure(Scene)"/>）→
        /// これ → 全車両リセットのパネル → Bot の行（<see cref="YakimaTankBotPanelPlacement.Ensure"/>。一覧の確かめ <see cref="YakimaTankSceneRegistry.Check"/> と
        /// 最後の確かめ <see cref="YakimaTankSceneRegistry.CheckBotField"/> を含む）の順に呼び、シーンの保存成功後に CommitFieldSettings を呼ぶ。
        /// </summary>
        public static PlacementResult PlaceFieldVehicles(YakimaTankSetupSettingsV0_8 a, YakimaTankSetupSettingsV0_8 b, Scene scene)
        {
            return PlaceFieldVehicles(a, b, scene, YakimaTankFieldLayout.CreateDefault());
        }

        /// <summary>枠の並びを差し替える入口。台数を 6 に固定しないことを試験で確かめるために分けてある。</summary>
        internal static PlacementResult PlaceFieldVehicles(YakimaTankSetupSettingsV0_8 a, YakimaTankSetupSettingsV0_8 b, Scene scene,
            YakimaTankFieldLayout layout)
        {
            var result = new PlacementResult();
            if (a == null || b == null || a == b)
            {
                result.Error = "異なる2つの設定が必要です。";
                return result;
            }

            // 型と設定版を最初に確かめる（RF-01）。未知の版の設定には開始位置を書かず、シーンも変えない。
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(a) ??
                                 YakimaTankSetupValidator.UnsupportedSettingsProblem(b);
            if (unsupported != null)
            {
                result.Error = unsupported;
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
            if (!YakimaTankDebugPanelPlacement.IsPanelPrefab(panelPrefab))
            {
                result.Error = "デバッグ UI の Prefab がありません: " + YakimaTankDebugPanelPlacement.PrefabPath;
                return result;
            }

            var roots = scene.GetRootGameObjects().Where(g => g.name == RootName).ToArray();
            if (roots.Length > 1)
            {
                result.Conflicts.Add($"管理用のルート {RootName} が {roots.Length} 個あります。1 つにしてください。");
                result.Error = "シーンが自動の管理と食い違っています。変えずに止めました: " + string.Join(" / ", result.Conflicts);
                return result;
            }

            Transform field = roots.Length == 1 ? roots[0].transform.Find(YakimaTankFieldPlacement.FieldName) : null;
            if (field == null)
            {
                result.Error = "フィールドが必要です。先にフィールドを置いてください。";
                return result;
            }

            Transform managed = roots[0].transform;
            if (!managed.gameObject.activeInHierarchy)
            {
                result.Conflicts.Add("管理用のルートが非表示になっています。");
            }

            if (!IsSameScale(managed.lossyScale, Vector3.one))
            {
                result.Conflicts.Add($"管理用のルートの大きさ {managed.lossyScale} が 1 倍ではありません。");
            }

            if (!field.gameObject.activeInHierarchy)
            {
                result.Conflicts.Add("フィールドが非表示になっています。");
            }

            if (!IsSameScale(field.lossyScale, Vector3.one))
            {
                result.Conflicts.Add($"フィールドの大きさ {field.lossyScale} が 1 倍ではありません。");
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

            result.Conflicts.AddRange(YakimaTankBotPanelPlacement.StructureProblems(scene, layout.Slots.Count));

            // 設定ごとに生成 Prefab を一度だけ確かめる（同じ Prefab の枠で同じ競合を繰り返さない）。
            var prefabs = new Dictionary<YakimaTankSetupSettingsV0_8, GameObject>();
            var boundsBySettings = new Dictionary<YakimaTankSetupSettingsV0_8, Bounds>();
            foreach (YakimaTankSetupSettingsV0_8 source in new[] { a, b })
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(source.outputPrefabPath);
                if (prefab == null)
                {
                    result.Conflicts.Add($"生成 Prefab がありません（{source.outputPrefabPath}）。先に生成してください。");
                    continue;
                }

                prefabs[source] = prefab;
                if (!prefabs.Values.Take(prefabs.Count - 1).Contains(prefab))
                {
                    CheckVehicleWiring(prefab, $"生成 Prefab（{source.outputPrefabPath}）", result.Conflicts);
                }
                if (!YakimaTankBounds.TryGetLocalBounds(prefab.transform, prefab.transform, out Bounds bounds))
                {
                    result.Conflicts.Add($"生成 Prefab（{source.outputPrefabPath}）にメッシュがないので、大きさが分かりません。");
                }
                else
                {
                    boundsBySettings[source] = bounds;
                }
            }

            var vehicles = new List<FieldVehicle>();
            var owners = new HashSet<YakimaTankSetupSettingsV0_8>();
            var ids = new HashSet<string>();
            var slotNames = new HashSet<string>();
            var bases = new Dictionary<YakimaTankSetupSettingsV0_8, string>();
            foreach (var slot in layout.Slots)
            {
                if (slot == null || string.IsNullOrEmpty(slot.Name) || !slotNames.Add(slot.Name))
                {
                    result.Conflicts.Add($"フィールドの枠の名前 {slot?.Name} が空か、重なっています。");
                    continue;
                }

                var source = slot.Team == YakimaTankFieldTeam.A ? a : b;
                bool lead = owners.Add(source);
                if (lead) bases[source] = string.IsNullOrEmpty(source.placementId) ? Guid.NewGuid().ToString("N") : source.placementId;
                string id = lead ? bases[source] : bases[source] + "_" + slot.Name;
                if (!ids.Add(id))
                {
                    result.Conflicts.Add(slot.Name + " の配置 ID が重複しています。");
                    continue;
                }

                if (!prefabs.TryGetValue(source, out GameObject prefab) || !boundsBySettings.TryGetValue(source, out Bounds bounds))
                {
                    continue;
                }

                Vector2[] patrol = YakimaTankFieldPatrol.Plan(layout, slot, out int patrolLoopStart);
                var pose = new FieldVehicle
                {
                    PatrolRoute = patrol.Select(p => field.TransformPoint(YakimaTankFieldLayout.At(p, 0f))).ToArray(),
                    PatrolLoopStart = patrolLoopStart,
                    Owner = lead ? source : null,
                    Prefab = prefab,
                    Id = id,
                    SlotName = slot.Name,
                    TeamId = TeamIdOf(slot.Team),
                    Position = field.TransformPoint(new Vector3(slot.Position.x, FloorGap - WheelBottom(prefab, bounds), slot.Position.y)),
                    Rotation = field.rotation * Quaternion.Euler(0, slot.Yaw, 0)
                };
                var matches = field.parent.Cast<Transform>().Where(t => t.name == ContainerName(id)).ToArray();
                if (matches.Length > 1) result.Conflicts.Add(slot.Name + " の配置が重複しています。");
                pose.Holder = matches.FirstOrDefault();
                if (pose.Holder != null)
                {
                    if (!pose.Holder.gameObject.activeInHierarchy)
                    {
                        result.Conflicts.Add($"{pose.Holder.name} が非表示になっています。");
                    }

                    // 先頭車は設定の姿勢と照合して手の移動を見つける。先頭車以外は姿勢を配置から決めるので、
                    // 配置の定数を直せば開始枠へ追随する（入れ物の中身だけを確かめる）。
                    if (lead)
                    {
                        CheckExisting(pose.Holder, prefab, source.hasPlacement,
                            source.placementPosition, source.placementRotation, result.Conflicts);
                    }
                    else
                    {
                        CheckContainer(pose.Holder, prefab, result.Conflicts);
                    }

                    pose.Instance = FindVehicleInstance(pose.Holder, prefab);
                    if (pose.Instance != null)
                    {
                        if (!pose.Instance.activeInHierarchy)
                        {
                            result.Conflicts.Add($"{pose.Holder.name} の車両が非表示になっています。");
                        }

                        CheckVehicleWiring(pose.Instance, pose.Holder.name + " の車両", result.Conflicts);
                        CheckPanel(pose.Holder, panelPrefab, result.Conflicts);
                    }
                }
                vehicles.Add(pose);
            }

            foreach (IGrouping<Vector2, YakimaTankFieldSlot> duplicate in layout.Slots.Where(s => s != null).GroupBy(s => s.Position).Where(g => g.Count() > 1))
            {
                result.Conflicts.Add($"フィールドの枠 {string.Join(", ", duplicate.Select(s => s.Name))} の開始位置が重なっています。");
            }

            foreach (Transform child in field.parent)
                if (child.name.StartsWith(PlacementPrefix, StringComparison.Ordinal) && !vehicles.Any(v => v.Holder == child))
                    result.Conflicts.Add("対応する開始枠がありません: " + child.name);
            CheckSceneVehicles(scene, managed, vehicles, result.Conflicts);
            if (result.Conflicts.Count != 0)
            {
                result.Error = "シーンが自動の管理と食い違っています。変えずに止めました: " + string.Join(" / ", result.Conflicts);
                return result;
            }

            foreach (var pose in vehicles)
            {
                bool create = pose.Holder == null;
                GameObject instance = create
                    ? InstantiateVehicle(scene, roots[0], pose.Prefab, pose.Id, pose.Position, pose.Rotation)
                    : FindVehicleInstance(pose.Holder, pose.Prefab);
                pose.Instance = instance;
                Transform holder = instance.transform.parent;
                pose.Holder = holder;
                if (!create && (Vector3.Distance(holder.position, pose.Position) > PositionTolerance ||
                                Quaternion.Angle(holder.rotation, pose.Rotation) > AngleTolerance))
                {
                    Undo.RecordObject(holder, "YakimaTank の開始枠へ移動");
                    holder.SetPositionAndRotation(pose.Position, pose.Rotation);
                    EditorSceneManager.MarkSceneDirty(scene);
                    result.Changes.Add("開始枠へ移動: " + holder.name);
                }
                if (create) result.Changes.Add("開始枠へ追加: " + holder.name);
                var panel = YakimaTankDebugPanelPlacement.EnsurePanel(new PlacementResult { Succeeded = true, Instance = instance });
                if (!panel.Succeeded)
                {
                    result.Error = panel.Error + " " + LeftoverNote;
                    return result;
                }
                if (panel.Created) result.Changes.Add("デバッグ UI を置いた: " + pose.Holder.name);
                if (pose.Owner == a)
                {
                    result.Instance = instance;
                    result.PlacementId = pose.Id;
                    result.Position = pose.Position;
                    result.Rotation = pose.Rotation.eulerAngles;
                    result.Created = create;
                }
            }

            // 一覧の順は階層順で決まるので、入れ物を枠順に並べる。ほかの管理物（フィールド・一覧・パネル）は後ろへ回る。
            for (int i = 0; i < vehicles.Count; i++)
            {
                if (vehicles[i].Holder.GetSiblingIndex() != i)
                {
                    Undo.RecordObject(managed, "YakimaTank の開始枠の順");
                    vehicles[i].Holder.SetSiblingIndex(i);
                    EditorSceneManager.MarkSceneDirty(scene);
                    if (!result.Changes.Contains("入れ物の順を枠順に合わせた"))
                    {
                        result.Changes.Add("入れ物の順を枠順に合わせた");
                    }
                }
            }

            RebuildRegistry(scene, result);
            if (YakimaTankSceneRegistry.FindVehicles(scene).Count != layout.Slots.Count)
            {
                result.Error = "登録台数が開始枠と一致しません。" + LeftoverNote;
                return result;
            }

            List<YakimaTankVehicleSync> listed = YakimaTankSceneRegistry.FindVehicles(scene);
            List<YakimaTankVehicleSync> expected = vehicles.Select(v =>
                (YakimaTankVehicleSync)UdonSharpEditorUtility.GetProxyBehaviour(
                    YakimaTankRuntimeValues.FindBehaviour(v.Instance, typeof(YakimaTankVehicleSync)))).ToList();
            if (!listed.SequenceEqual(expected))
            {
                result.Error = "シーンの車両の一覧の順が、枠の順（" +
                               string.Join(", ", vehicles.Select(v => v.SlotName)) + "）と違います。" + LeftoverNote;
                return result;
            }

            for (int i = 0; i < vehicles.Count; i++)
            {
                result.FieldVehicles.Add(new YakimaTankFieldVehicleInfo
                {
                    PlacementId = vehicles[i].Id, SlotName = vehicles[i].SlotName, TeamId = vehicles[i].TeamId, DisplayName = vehicles[i].Prefab.name, VehicleSync = expected[i],
                    PatrolRoute = vehicles[i].PatrolRoute, PatrolLoopStart = vehicles[i].PatrolLoopStart
                });
            }

            // 車両を置き換えると一覧が変わる。前からある Bot の行は、古い対応のまま下の確かめに掛けない。
            YakimaTankBotPanelPlacement.Rewire(scene, result.FieldVehicles, result.Changes);
            if (!ConfirmPlaced(scene, result))
            {
                return result;
            }

            result.PendingFieldSettings = () => SaveFieldSettings(vehicles);
            result.Succeeded = true;
            return result;
        }

        /// <summary>
        /// シーンの車両がすべて、開始枠の入れ物の中の車両か。管理の外の車両と、入れ物の中でも
        /// 車両インスタンスの外にある同期は、黙って一覧へ入れずに競合にする。
        /// </summary>
        private static void CheckSceneVehicles(Scene scene, Transform managed, List<FieldVehicle> vehicles, List<string> conflicts)
        {
            var reported = new List<Transform>();
            foreach (YakimaTankVehicleSync sync in YakimaTankSceneRegistry.FindVehicles(scene))
            {
                if (!vehicles.Any(v => v.Instance != null && sync.transform.IsChildOf(v.Instance.transform)))
                {
                    reported.Add(sync.transform);
                    string where = managed != null && sync.transform.IsChildOf(managed) ? "管理用のルートの下" : "管理の外";
                    conflicts.Add($"{where}に、開始枠へ割り当てられない車両があります: {PathOf(sync.transform)}" +
                                  "（別の Prefab の車両か、入れ物の外に置かれた車両です）。");
                }
            }

            // 同期の Udon だけが消えた車両も、管理外の車両として見つける。
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (UdonBehaviour behaviour in root.GetComponentsInChildren<UdonBehaviour>(true))
                {
                    if (UdonSharpEditorUtility.GetUdonSharpBehaviourType(behaviour) != typeof(YakimaTankVehicle) ||
                        vehicles.Any(v => v.Instance != null && behaviour.transform.IsChildOf(v.Instance.transform)) ||
                        reported.Any(t => behaviour.transform.IsChildOf(t)))
                    {
                        continue;
                    }

                    string where = managed != null && behaviour.transform.IsChildOf(managed) ? "管理用のルートの下" : "管理の外";
                    conflicts.Add($"{where}に、開始枠へ割り当てられない車両があります: {PathOf(behaviour.transform)}" +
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

            string formatProblem = YakimaTankSceneRegistry.SyncFormatProblem(root);
            if (formatProblem != null)
            {
                conflicts.Add($"{label}: {formatProblem}");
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
        private static void CheckPanel(Transform holder, GameObject panelPrefab, List<string> conflicts)
        {
            GameObject panel = holder.Cast<Transform>().Select(c => c.gameObject)
                .FirstOrDefault(g => YakimaTankDebugPanelPlacement.IsPanel(g));
            if (panel == null)
            {
                return;
            }

            if (!panel.activeInHierarchy)
            {
                conflicts.Add($"{holder.name} のデバッグ UI が非表示になっています。");
            }

            if ((panel.transform.localScale - panelPrefab.transform.localScale).sqrMagnitude >
                PositionTolerance * PositionTolerance)
            {
                conflicts.Add($"{holder.name} のデバッグ UI の大きさが変わっています。");
            }

            foreach (var added in PrefabUtility.GetAddedComponents(panel))
            {
                conflicts.Add($"{holder.name} のデバッグ UI に足したコンポーネントがあります: {added.instanceComponent.GetType().Name}");
            }

            foreach (var added in PrefabUtility.GetAddedGameObjects(panel))
            {
                conflicts.Add($"{holder.name} のデバッグ UI に足したオブジェクトがあります: {added.instanceGameObject.name}");
            }

            foreach (var removed in PrefabUtility.GetRemovedComponents(panel))
            {
                conflicts.Add($"{holder.name} のデバッグ UI から消したコンポーネントがあります: {removed.assetComponent.GetType().Name}");
            }

            foreach (var removed in PrefabUtility.GetRemovedGameObjects(panel))
            {
                conflicts.Add($"{holder.name} のデバッグ UI から消したオブジェクトがあります: {removed.assetGameObject.name}");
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

                conflicts.Add($"{holder.name} のデバッグ UI に手で変えた所があります: {modification.instanceObject.name}");
            }
        }

        /// <summary>
        /// 一覧を作り直したときに、全車両リセットの受付が古い一覧を指したままにならないよう入れ直す
        /// （リセットパネルの配置と同じ扱い）。
        /// </summary>
        private static void RewireResetController(Scene scene, PlacementResult result)
        {
            YakimaTankResetController controller = YakimaTankSceneRegistry.FindResetControllers(scene).FirstOrDefault();
            YakimaTankVehicleRegistry registry = YakimaTankSceneRegistry.FindRegistries(scene).FirstOrDefault();
            if (controller == null || registry == null || controller.registry == registry)
            {
                return;
            }

            Undo.RecordObject(controller, "YakimaTank の全車両リセットの受付");
            controller.registry = registry;
            UdonSharpEditorUtility.CopyProxyToUdon(controller);
            EditorUtility.SetDirty(controller);
            EditorUtility.SetDirty(UdonSharpEditorUtility.GetBackingUdonBehaviour(controller));
            EditorSceneManager.MarkSceneDirty(scene);
            result.Changes.Add("全車両リセットの受付に、シーンの車両の一覧を入れた");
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

        private static int TeamIdOf(YakimaTankFieldTeam team)
        {
            switch (team)
            {
                case YakimaTankFieldTeam.A:
                    return YakimaTankBotModeSettings.TeamA;
                case YakimaTankFieldTeam.B:
                    return YakimaTankBotModeSettings.TeamB;
                default:
                    return YakimaTankBotModeSettings.TeamUnknown;
            }
        }

        private static void SaveFieldSettings(IEnumerable<FieldVehicle> vehicles)
        {
            foreach (var pose in vehicles.Where(v => v.Owner != null))
            {
                var owner = pose.Owner;
                if (owner.hasPlacement && owner.placementId == pose.Id && owner.placementPosition == pose.Position &&
                    Quaternion.Euler(owner.placementRotation) == pose.Rotation) continue;
                Undo.RecordObject(owner, "YakimaTank の開始位置");
                owner.hasPlacement = true;
                owner.placementId = pose.Id;
                owner.placementPosition = pose.Position;
                owner.placementRotation = pose.Rotation.eulerAngles;
                EditorUtility.SetDirty(owner);
                AssetDatabase.SaveAssetIfDirty(owner);
            }
        }

        private static void CheckExisting(Transform container, GameObject prefab, bool hasPlacement, Vector3 position, Vector3 rotation, List<string> conflicts)
        {
            if (!hasPlacement)
            {
                conflicts.Add("シーンに車両があるのに、設定に配置の位置がありません。");
            }
            else
            {
                if (IsPositionMoved(container, position))
                {
                    conflicts.Add($"入れ物の位置 {container.position} が、設定の位置 {position} と違います。");
                }

                if (IsRotationMoved(container, rotation))
                {
                    conflicts.Add($"入れ物の向き {container.eulerAngles} が、設定の向き {rotation} と違います。");
                }
            }

            CheckContainer(container, prefab, conflicts);
        }

        private static bool IsPositionMoved(Transform container, Vector3 position)
        {
            return Vector3.Distance(container.position, position) > PositionTolerance;
        }

        private static bool IsRotationMoved(Transform container, Vector3 rotation)
        {
            return Quaternion.Angle(container.rotation, Quaternion.Euler(rotation)) > AngleTolerance;
        }

        /// <summary>入れ物の位置か向きが、設定の配置の位置と違うか（設定に位置がないときも）。true の間は <see cref="Place"/> が競合で止まる。</summary>
        internal static bool IsContainerMoved(YakimaTankSetupSettingsV0_8 settings, Transform container)
        {
            return !settings.hasPlacement || IsPositionMoved(container, settings.placementPosition) || IsRotationMoved(container, settings.placementRotation);
        }

        /// <summary>
        /// 利用者が動かした入れ物の今の位置と向きを、設定の配置の位置にする。できなければ理由を返す。シーンと配置 ID は変えない。
        /// <see cref="Place"/> の中で自動ではしない。うっかり動かした車両の位置まで、意図した配置として残してしまうため。
        /// </summary>
        internal static string AdoptContainerPose(YakimaTankSetupSettingsV0_8 settings, Transform container)
        {
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(settings);
            if (unsupported != null)
            {
                return unsupported;
            }

            // 設定に未保存の編集があるときは保存しない。頼まれていない編集まで一緒にファイルへ入るため。
            bool hadUnsaved = EditorUtility.IsDirty(settings);
            Undo.RecordObject(settings, "YakimaTank の配置の位置");
            settings.hasPlacement = true;
            settings.placementPosition = container.position;
            settings.placementRotation = container.eulerAngles;
            EditorUtility.SetDirty(settings);
            if (!hadUnsaved)
            {
                AssetDatabase.SaveAssetIfDirty(settings);
            }

            return null;
        }

        /// <summary>
        /// 入れ物の中身の確かめ（姿勢は見ない）。車両 1 台と、その車両を指すデバッグ UI 1 枚までを許し、
        /// 車両インスタンスの手の変更・追加物・大きさの変更を見つける。フィールド配置の先頭車以外は姿勢を
        /// 配置から決めるので、姿勢の確かめと分けてここを使う。
        /// </summary>
        private static void CheckContainer(Transform container, GameObject prefab, List<string> conflicts)
        {
            if (!IsSameScale(container.lossyScale, Vector3.one))
            {
                conflicts.Add($"入れ物の大きさ {container.lossyScale} が 1 倍ではありません。");
            }

            if (container.GetComponents<Component>().Length != 1)
            {
                conflicts.Add("入れ物にコンポーネントが足されています。");
            }

            // 入れ物の中は、車両 1 台と、その車両を指すデバッグ UI 1 枚まで。開発ワールドの更新はパネルを並べて置くので、
            // パネルを競合にすると 2 回目の更新が止まる。それ以外の追加物は、手の変更として今までどおり止める。
            GameObject instance = null;
            var panels = new List<GameObject>();
            foreach (Transform child in container)
            {
                if (IsInstanceOf(child.gameObject, prefab))
                {
                    if (instance == null)
                    {
                        instance = child.gameObject;
                    }
                    else
                    {
                        conflicts.Add($"入れ物の中に車両が 2 台以上あります: {child.name}");
                    }
                }
                else if (YakimaTankDebugPanelPlacement.IsPanel(child.gameObject))
                {
                    panels.Add(child.gameObject);
                }
                else
                {
                    conflicts.Add($"{child.name} は、生成 Prefab（{AssetDatabase.GetAssetPath(prefab)}）のインスタンスではありません（デバッグ UI でもありません）。");
                }
            }

            if (instance == null)
            {
                conflicts.Add($"入れ物の中に、生成 Prefab（{AssetDatabase.GetAssetPath(prefab)}）のインスタンスの車両がありません。");
                return;
            }

            if (panels.Count > 1)
            {
                conflicts.Add($"入れ物の中にデバッグ UI が {panels.Count} 枚あります（1 枚まで）。");
            }

            foreach (GameObject panel in panels)
            {
                if (!YakimaTankDebugPanelPlacement.PointsTo(panel, instance))
                {
                    conflicts.Add($"デバッグ UI {panel.name} が、この入れ物の車両を指していません（車両の指定がないか、別の車両）。");
                }
            }

            if (instance.transform.localPosition.sqrMagnitude > PositionTolerance * PositionTolerance ||
                Quaternion.Angle(instance.transform.localRotation, Quaternion.identity) > AngleTolerance)
            {
                conflicts.Add($"{instance.name} が入れ物の中で動かされています。");
            }

            if (!IsSameScale(instance.transform.localScale, prefab.transform.localScale))
            {
                conflicts.Add($"{instance.name} の大きさ {instance.transform.localScale} が、生成 Prefab の {prefab.transform.localScale} と違います。");
            }

            PropertyModification[] modifications = PrefabUtility.GetPropertyModifications(instance) ?? new PropertyModification[0];
            foreach (var modification in PrefabUtility.GetObjectOverrides(instance, false))
            {
                if (modification.instanceObject == instance.transform || IsAutomaticOnly(modification.instanceObject, modifications))
                {
                    continue;
                }

                conflicts.Add("手で変えた所があります: " + Describe(modification.instanceObject));
            }

            foreach (var added in PrefabUtility.GetAddedComponents(instance))
            {
                conflicts.Add("足したコンポーネントがあります: " + Describe(added.instanceComponent));
            }

            foreach (var added in PrefabUtility.GetAddedGameObjects(instance))
            {
                conflicts.Add("足したオブジェクトがあります: " + Describe(added.instanceGameObject));
            }

            foreach (var removed in PrefabUtility.GetRemovedComponents(instance))
            {
                conflicts.Add("消したコンポーネントがあります: " + Describe(removed.assetComponent));
            }

            foreach (var removed in PrefabUtility.GetRemovedGameObjects(instance))
            {
                conflicts.Add("消したオブジェクトがあります: " + Describe(removed.assetGameObject));
            }
        }

        private static bool IsInstanceOf(GameObject candidate, GameObject prefab)
        {
            return PrefabUtility.IsOutermostPrefabInstanceRoot(candidate) && PrefabUtility.GetCorrespondingObjectFromSource(candidate) == prefab;
        }

        /// <summary>入れ物の中の車両。子の順番に頼らず、生成 Prefab のインスタンスで見分ける。</summary>
        internal static GameObject FindVehicleInstance(Transform container, GameObject prefab)
        {
            foreach (Transform child in container)
            {
                if (IsInstanceOf(child.gameObject, prefab))
                {
                    return child.gameObject;
                }
            }

            return null;
        }

        private static bool IsSameScale(Vector3 scale, Vector3 expected)
        {
            return (scale - expected).sqrMagnitude <= ScaleTolerance * ScaleTolerance;
        }

        /// <summary>
        /// 自動で書く上書きだけか。ほかの差分が 1 つでもあれば手の変更として数える。
        /// U# は、Prefab のインスタンスの U# の部品に、元の部品への参照（serializationData.Prefab）を自分で記録する。
        /// また、版を上げてスクリプトの同期方式が変わると（0.3.0 で車両の Udon を Manual にした）、U# はコンパイルのときにシーンのインスタンスの側で直す。
        /// これを手の変更とみなすと、利用者が版を上げた後の配置が止まる。
        /// 車両の開始姿勢は、一覧の更新（<see cref="YakimaTankSceneRegistry.RecordSpawnPoses"/>）が車体の位置から記録する。
        /// </summary>
        private static bool IsAutomaticOnly(Object instanceObject, PropertyModification[] modifications)
        {
            Object source = PrefabUtility.GetCorrespondingObjectFromSource(instanceObject);
            List<PropertyModification> own = modifications.Where(m => m.target == source).ToList();
            return own.Count > 0 && own.All(m => (m.propertyPath == UdonSharpPrefabLinkPath && m.objectReference == source)
                                                 || IsScriptSyncMethod(instanceObject, m)
                                                 || IsSpawnPose(instanceObject, m));
        }

        private static bool IsSpawnPose(Object instanceObject, PropertyModification modification)
        {
            string path = modification.propertyPath;
            return instanceObject is YakimaTankVehicle
                   && (path == nameof(YakimaTankVehicle.hasSpawnPose)
                       || path.StartsWith(nameof(YakimaTankVehicle.spawnPosition) + ".", StringComparison.Ordinal)
                       || path.StartsWith(nameof(YakimaTankVehicle.spawnRotation) + ".", StringComparison.Ordinal));
        }

        private static bool IsScriptSyncMethod(Object instanceObject, PropertyModification modification)
        {
            return modification.propertyPath == SyncMethodPath
                   && instanceObject is UdonBehaviour udon
                   && YakimaTankSetupService.TryGetSyncType(UdonSharpEditorUtility.GetUdonSharpBehaviourType(udon), out Networking.SyncType expected)
                   && modification.value == ((int)expected).ToString();
        }

        private static string Describe(Object target)
        {
            if (target is Component component)
            {
                return component.gameObject.name + " の " + component.GetType().Name;
            }

            return target == null ? "(なし)" : target.name;
        }

        /// <summary>
        /// 初回の位置。最初の Spawn の前方に、車両の長さの半分と余白だけ離し、真下の床に転輪が接する高さにする。
        /// ほかのコライダーと重なれば、車両の長さずつ前へずらす。
        /// </summary>
        public static bool TryFindFirstPose(GameObject prefab, Scene scene, out Vector3 position, out Quaternion rotation, out string error)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (!TryGetSpawn(scene, out Vector3 spawnPosition, out Vector3 forward, out error))
            {
                return false;
            }

            rotation = Quaternion.LookRotation(forward, Vector3.up);

            if (!YakimaTankBounds.TryGetLocalBounds(prefab.transform, prefab.transform, out Bounds bounds))
            {
                error = "生成 Prefab にメッシュがないので、大きさが分かりません。";
                return false;
            }

            float wheelBottom = WheelBottom(prefab, bounds);
            float length = Mathf.Max(bounds.size.z, bounds.size.x);
            PhysicsScene physics = scene.GetPhysicsScene();
            Physics.SyncTransforms();
            for (int attempt = 0; attempt < PlacementAttempts; attempt++)
            {
                Vector3 candidate = spawnPosition + forward * (length * 0.5f + SpawnMargin + attempt * length);
                if (!TryFindFloor(physics, candidate, out RaycastHit floor))
                {
                    error = $"Spawn の前方（{candidate}）の下に床が見つかりません。";
                    return false;
                }

                position = new Vector3(candidate.x, floor.point.y - wheelBottom + FloorGap, candidate.z);
                Vector3 center = position + rotation * bounds.center + Vector3.up * 0.1f;
                var hits = new Collider[16];
                int count = physics.OverlapBox(center, bounds.extents * 0.95f, hits, rotation, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                bool blocked = hits.Take(count).Any(hit => hit != floor.collider) || !IsFlatUnder(physics, candidate, rotation, bounds, floor);
                if (!blocked)
                {
                    return true;
                }
            }

            error = "Spawn の前方に、車両が重ならずに置ける場所が見つかりません。";
            return false;
        }

        /// <summary>最初の Spawn（なければ記述子）の位置と、水平にした前方。</summary>
        internal static bool TryGetSpawn(Scene scene, out Vector3 position, out Vector3 forward, out string error)
        {
            position = Vector3.zero;
            forward = Vector3.forward;
            error = null;
            VRC_SceneDescriptor descriptor = scene.GetRootGameObjects()
                .SelectMany(g => g.GetComponentsInChildren<VRC_SceneDescriptor>(true))
                .FirstOrDefault();
            if (descriptor == null)
            {
                error = "シーンに VRC_SceneDescriptor がないので、Spawn の位置が分かりません。";
                return false;
            }

            Transform spawn = descriptor.spawns != null && descriptor.spawns.Length > 0 && descriptor.spawns[0] != null
                ? descriptor.spawns[0]
                : descriptor.transform;
            position = spawn.position;
            Vector3 flat = Vector3.ProjectOnPlane(spawn.forward, Vector3.up);
            forward = flat.sqrMagnitude < 0.0001f ? Vector3.forward : flat.normalized;
            return true;
        }

        /// <summary>
        /// 真ん中の真下だけで床を決めると、小さな台の上を床とみなして車両を載せてしまう。
        /// 車両の下の四隅も、ほぼ同じ高さに床があることを確かめる（床が複数のコライダーでもよい）。
        /// </summary>
        private static bool IsFlatUnder(PhysicsScene physics, Vector3 candidate, Quaternion rotation, Bounds bounds, RaycastHit floor)
        {
            foreach (float sx in new[] { -1f, 1f })
            {
                foreach (float sz in new[] { -1f, 1f })
                {
                    var corner = new Vector3(bounds.center.x + sx * bounds.extents.x * 0.9f, 0f, bounds.center.z + sz * bounds.extents.z * 0.9f);
                    if (!TryFindFloor(physics, candidate + rotation * corner, out RaycastHit hit) ||
                        Mathf.Abs(hit.point.y - floor.point.y) > MaxFloorStep)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool TryFindFloor(PhysicsScene physics, Vector3 candidate, out RaycastHit floor)
        {
            var hits = new RaycastHit[16];
            int count = physics.Raycast(candidate + Vector3.up * FloorSearchAbove, Vector3.down, hits, FloorSearchAbove + FloorSearchBelow,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            floor = hits.Take(count).OrderBy(hit => hit.distance).FirstOrDefault();
            return count > 0;
        }

        /// <summary>サスペンションが伸びきったときの、転輪のいちばん下の高さ（Prefab の座標）。</summary>
        private static float WheelBottom(GameObject prefab, Bounds bounds)
        {
            WheelCollider[] wheels = prefab.GetComponentsInChildren<WheelCollider>(true);
            if (wheels.Length == 0)
            {
                return bounds.min.y;
            }

            return wheels.Min(wheel =>
                prefab.transform.InverseTransformPoint(wheel.transform.position).y - wheel.suspensionDistance - wheel.radius);
        }
    }
}
