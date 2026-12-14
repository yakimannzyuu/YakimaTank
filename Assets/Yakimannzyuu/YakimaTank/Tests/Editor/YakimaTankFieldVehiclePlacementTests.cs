using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VRC.SDK3.Components;
using VRC.Udon;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    public class YakimaTankFieldVehiclePlacementTests
    {
        private const float Tolerance = 0.001f;

        private TestWorkspace _workspace;
        private YakimaTankSetupSettings _settings;
        private Scene _scene;
        private Transform _spawn;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _settings = _workspace.CreateSettings(_workspace.CreateModel());
            Assert.That(YakimaTankSetupService.Generate(_settings).Succeeded, Is.True);

            _scene = TestWorkspace.OpenEmptyScene();
            GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ground.name = "Ground";
            ground.transform.position = new Vector3(0f, -0.5f, 0f);
            ground.transform.localScale = new Vector3(400f, 1f, 400f);

            // Spawn は原点からずらして回し、開始位置が Spawn から決まるフィールドの座標で決まることを確かめる。
            var world = new GameObject("VRCWorld");
            _spawn = new GameObject("Spawn").transform;
            _spawn.SetParent(world.transform, false);
            _spawn.SetPositionAndRotation(new Vector3(3f, 0f, -7f), Quaternion.Euler(0f, 30f, 0f));
            world.AddComponent<VRCSceneDescriptor>().spawns = new[] { _spawn };
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            yield return TestWorkspace.WaitForDelayCalls();
            TestWorkspace.OpenEmptyScene();
            _workspace.Dispose();
        }

        private Transform Managed()
        {
            return _scene.GetRootGameObjects().SingleOrDefault(g => g.name == YakimaTankScenePlacement.RootName)?.transform;
        }

        private Transform SlotContainer(string slotName)
        {
            return Managed()?.Find(YakimaTankScenePlacement.ContainerName("field-" + slotName.ToLowerInvariant()));
        }

        private GameObject Prefab()
        {
            return AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
        }

        private static string Joined(IEnumerable<string> lines)
        {
            return string.Join(" / ", lines);
        }

        private string Snapshot()
        {
            Transform managed = Managed();
            if (managed == null)
            {
                return "(管理用のルートなし)";
            }

            return string.Join("\n", managed.GetComponentsInChildren<Transform>(true).Select(t =>
                YakimaTankModelPaths.GetPath(t, null) + "|" + t.position.ToString("F4") + t.rotation.ToString("F4") + "|" + t.childCount));
        }

        private void AssertRegistryOrder(FieldVehiclePlacementResult result)
        {
            YakimaTankVehicleRegistry registry = YakimaTankSceneRegistry.FindRegistries(_scene).Single();
            Assert.That(registry.vehicles, Has.Length.EqualTo(result.Vehicles.Count), "一覧の台数");
            for (int i = 0; i < result.Vehicles.Count; i++)
            {
                Assert.That(registry.vehicles[i].transform.IsChildOf(result.Vehicles[i].transform), Is.True,
                    $"一覧の {i} 番目が枠 {result.SlotNames[i]} の車両でない");
                var vehicle = (YakimaTankVehicle)UdonSharpEditorUtility.GetProxyBehaviour(
                    YakimaTankRuntimeValues.FindVehicle(result.Vehicles[i]));
                Assert.That(vehicle.hasSpawnPose, Is.True, result.SlotNames[i] + " の開始姿勢");
                Assert.That(Vector3.Distance(vehicle.spawnPosition, result.Vehicles[i].transform.position), Is.LessThan(Tolerance),
                    result.SlotNames[i] + " の開始姿勢の位置");
                Assert.That(Quaternion.Angle(vehicle.spawnRotation, result.Vehicles[i].transform.rotation), Is.LessThan(0.01f),
                    result.SlotNames[i] + " の開始姿勢の向き");
            }

            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, "一覧の確かめ");
        }

        /// <summary>デバッグ UI の Prefab のインスタンスを入れ物に置く。vehicleRoot が null なら車両を指定しない。</summary>
        private static GameObject AddPanel(Transform container, GameObject vehicleRoot)
        {
            GameObject prefab = YakimaTankDebugPanelPlacement.LoadPrefab();
            Assert.That(prefab, Is.Not.Null, "デバッグ UI の Prefab がない");
            var panel = (GameObject)PrefabUtility.InstantiatePrefab(prefab, container.gameObject.scene);
            panel.transform.SetParent(container, false);
            UdonBehaviour udon = YakimaTankRuntimeValues.FindBehaviour(panel, typeof(YakimaTankDebugPanel));
            var proxy = (YakimaTankDebugPanel)UdonSharpEditorUtility.GetProxyBehaviour(udon);
            proxy.vehicle = vehicleRoot == null
                ? null
                : (YakimaTankVehicle)UdonSharpEditorUtility.GetProxyBehaviour(YakimaTankRuntimeValues.FindVehicle(vehicleRoot));
            UdonSharpEditorUtility.CopyProxyToUdon(proxy);
            return panel;
        }

        private Transform MakeLegacyContainer(string placementId, GameObject prefab)
        {
            Transform managed = Managed();
            if (managed == null)
            {
                managed = new GameObject(YakimaTankScenePlacement.RootName).transform;
            }

            var container = new GameObject(YakimaTankScenePlacement.ContainerName(placementId)).transform;
            container.SetParent(managed, false);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, _scene);
            instance.transform.SetParent(container, false);
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            return container;
        }

        private static YakimaTankFieldLayout LayoutWithSlots(params YakimaTankFieldSlot[] slots)
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            layout.Slots.Clear();
            layout.Slots.AddRange(slots);
            return layout;
        }

        [Test]
        public void 初回は両軍3台ずつを枠の姿勢と向きで置きパネルと一覧を枠順にする()
        {
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True, "前提：フィールドがある");
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            Assert.That(YakimaTankFieldPlacement.TryGetPose(_scene, out Vector3 origin, out Quaternion fieldRotation, out string error),
                Is.True, error);
            GameObject prefab = Prefab();
            float wheelBottom = prefab.GetComponentsInChildren<WheelCollider>(true)
                .Min(w => prefab.transform.InverseTransformPoint(w.transform.position).y - w.suspensionDistance - w.radius);

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(result.Succeeded, Is.True, result.Error + " " + Joined(result.Conflicts));
            Assert.That(result.CreatedCount, Is.EqualTo(6));
            Assert.That(result.AdoptedCount, Is.EqualTo(0));
            Assert.That(result.SlotNames, Is.EqualTo(new[] { "A1", "A2", "A3", "B1", "B2", "B3" }));
            Assert.That(Managed().Cast<Transform>().Take(6).Select(t => t.name),
                Is.EqualTo(result.SlotNames.Select(n => YakimaTankScenePlacement.ContainerName("field-" + n.ToLowerInvariant()))),
                "入れ物の兄弟順が枠順");
            for (int i = 0; i < layout.Slots.Count; i++)
            {
                YakimaTankFieldSlot slot = layout.Slots[i];
                Transform container = SlotContainer(slot.Name);
                Assert.That(container, Is.Not.Null, slot.Name);
                Vector3 expected = origin + fieldRotation * new Vector3(slot.Position.x, -wheelBottom + 0.05f, slot.Position.y);
                Assert.That(Vector3.Distance(container.position, expected), Is.LessThan(Tolerance), slot.Name + " の位置");
                Quaternion expectedRotation = fieldRotation * Quaternion.Euler(0f, slot.Yaw, 0f);
                Assert.That(Quaternion.Angle(container.rotation, expectedRotation), Is.LessThan(0.01f), slot.Name + " の向き");
                float forwardDot = Vector3.Dot(container.forward, fieldRotation * Vector3.forward);
                Assert.That(forwardDot, Is.EqualTo(slot.Team == YakimaTankFieldTeam.A ? 1f : -1f).Within(0.001f),
                    slot.Name + " は自軍の向き");
                Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(result.Vehicles[i]), Is.SameAs(prefab), slot.Name + " の Prefab");
                Assert.That(result.Vehicles[i].transform.parent, Is.SameAs(container), slot.Name + " の入れ物");
                Assert.That(container.Cast<Transform>().Count(t => YakimaTankDebugPanelPlacement.IsPanel(t.gameObject)), Is.EqualTo(1),
                    slot.Name + " のパネルは 1 枚");
                Assert.That(YakimaTankDebugPanelPlacement.PointsTo(result.Panels[i], result.Vehicles[i]), Is.True,
                    slot.Name + " のパネルが自車を指す");
            }

            AssertRegistryOrder(result);
        }

        [Test]
        public void 二回目は同じ車両とパネルで何も書き換えない()
        {
            FieldVehiclePlacementResult first = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);
            Assert.That(first.Succeeded, Is.True, first.Error);
            string scenePath = _workspace.Folder + "/FieldVehicles.unity";
            Assert.That(EditorSceneManager.SaveScene(_scene, scenePath), Is.True);
            string hash = TestWorkspace.Hash(scenePath);

            FieldVehiclePlacementResult second = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + Joined(second.Conflicts));
            Assert.That(second.CreatedCount, Is.EqualTo(0));
            Assert.That(second.AdoptedCount, Is.EqualTo(0));
            Assert.That(second.Vehicles, Is.EqualTo(first.Vehicles), "車両は同じ物");
            Assert.That(second.Panels, Is.EqualTo(first.Panels), "パネルは同じ物");
            Assert.That(second.Changes, Has.Count.EqualTo(1));
            Assert.That(second.Changes[0], Does.Contain("変更なし"));
            Assert.That(_scene.isDirty, Is.False, "書き換えていない");
            Assert.That(TestWorkspace.Hash(scenePath), Is.EqualTo(hash));
            AssertRegistryOrder(second);
        }

        [UnityTest]
        public IEnumerator 保存して再読込して再実行しても姿勢と一覧順と物が一致する()
        {
            FieldVehiclePlacementResult first = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);
            Assert.That(first.Succeeded, Is.True, first.Error);
            string scenePath = _workspace.Folder + "/FieldVehicles.unity";
            Assert.That(EditorSceneManager.SaveScene(_scene, scenePath), Is.True);
            string snapshot = Snapshot();
            string[] ids = Managed().GetComponentsInChildren<Transform>(true)
                .Select(t => GlobalObjectId.GetGlobalObjectIdSlow(t.gameObject).ToString()).ToArray();
            string prefabGuid = AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath);

            string settingsPath = AssetDatabase.GetAssetPath(_settings);
            yield return TestWorkspace.WaitForDelayCalls();
            _scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            // 設定はシーンを開き直すと解放されることがあるので、パスから読み直す。
            _settings = AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettings>(settingsPath);
            FieldVehiclePlacementResult second = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + Joined(second.Conflicts));
            Assert.That(second.CreatedCount, Is.EqualTo(0));
            Assert.That(Snapshot(), Is.EqualTo(snapshot), "姿勢と構成");
            Assert.That(Managed().GetComponentsInChildren<Transform>(true)
                    .Select(t => GlobalObjectId.GetGlobalObjectIdSlow(t.gameObject).ToString()),
                Is.EqualTo(ids), "作り直さず同じ物");
            Assert.That(AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath), Is.EqualTo(prefabGuid), "生成 Prefab の GUID");
            Assert.That(_scene.isDirty, Is.False, "書き換えていない");
            AssertRegistryOrder(second);
        }

        [Test]
        public void 既存の単体配置は空き枠へ引き継ぎ参照とパネルと設定を保つ()
        {
            PlacementResult single = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(single.Succeeded, Is.True, single.Error);
            PanelPlacementResult panel = YakimaTankDebugPanelPlacement.EnsurePanel(single);
            Assert.That(panel.Succeeded, Is.True, panel.Error);
            var holder = new GameObject("Holder");
            var constraint = holder.AddComponent<LookAtConstraint>();
            constraint.AddSource(new ConstraintSource { sourceTransform = single.Instance.transform, weight = 1f });

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(result.Succeeded, Is.True, result.Error + " " + Joined(result.Conflicts));
            Assert.That(result.AdoptedCount, Is.EqualTo(1));
            Assert.That(result.CreatedCount, Is.EqualTo(5));
            Assert.That(result.Vehicles[0], Is.SameAs(single.Instance), "引き継いだ車両は同じ物（A1）");
            Assert.That(result.Panels[0], Is.SameAs(panel.Panel), "パネルも同じ物");
            Assert.That(constraint.GetSource(0).sourceTransform, Is.SameAs(single.Instance.transform), "外からの参照");
            Assert.That(_settings.placementId, Is.EqualTo("field-a1"), "設定の配置 ID も枠へ移る");
            Assert.That(Vector3.Distance(_settings.placementPosition, SlotContainer("A1").position), Is.LessThan(Tolerance));
            AssertRegistryOrder(result);

            PlacementResult again = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(again.Succeeded, Is.True, again.Error + " " + Joined(again.Conflicts));
            Assert.That(again.Instance, Is.SameAs(single.Instance), "単体配置を呼んでも車両は増えない");
            Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene), Has.Count.EqualTo(6));
        }

        [Test]
        public void 既存の枠の姿勢は配置に追随する()
        {
            FieldVehiclePlacementResult first = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);
            Assert.That(first.Succeeded, Is.True, first.Error);
            Transform container = SlotContainer("A1");
            Vector3 expected = container.position;
            container.position = expected + Vector3.right;

            FieldVehiclePlacementResult second = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + Joined(second.Conflicts));
            Assert.That(second.Vehicles[0], Is.SameAs(first.Vehicles[0]));
            Assert.That(Vector3.Distance(container.position, expected), Is.LessThan(Tolerance), "配置の姿勢へ戻る");
            AssertRegistryOrder(second);
        }

        [Test]
        public void 入れ物に追加物があれば何も変えずに止める()
        {
            Assert.That(YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene).Succeeded, Is.True);
            new GameObject("Extra").transform.SetParent(SlotContainer("B2"), false);
            string before = Snapshot();

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("Extra")), Is.True, Joined(result.Conflicts));
            Assert.That(Snapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 別の車両を指すパネルがあれば何も変えずに止める()
        {
            FieldVehiclePlacementResult first = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);
            Assert.That(first.Succeeded, Is.True, first.Error);
            Transform container = SlotContainer("A2");
            Object.DestroyImmediate(first.Panels[1]);
            AddPanel(container, first.Vehicles[0]);
            string before = Snapshot();

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("車両を指していません")), Is.True, Joined(result.Conflicts));
            Assert.That(Snapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 枠の入れ物が重なっていれば何も変えずに止める()
        {
            Assert.That(YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene).Succeeded, Is.True);
            Transform duplicate = Object.Instantiate(SlotContainer("A1").gameObject, Managed()).transform;
            duplicate.name = SlotContainer("A1").name;
            string before = Snapshot();

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("A1") && c.Contains("2 個以上")), Is.True, Joined(result.Conflicts));
            Assert.That(Snapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 管理の外の車両があれば何も作らずに止める()
        {
            var unmanaged = (GameObject)PrefabUtility.InstantiatePrefab(Prefab(), _scene);
            unmanaged.transform.position = new Vector3(20f, 1f, 20f);

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("管理の外")), Is.True, Joined(result.Conflicts));
            Assert.That(Managed(), Is.Null, "管理用のルートも作らない");
            Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene), Has.Count.EqualTo(1));
        }

        [Test]
        public void 別のPrefabの入れ物があれば引き継がずに止める()
        {
            MakeLegacyContainer("other", _settings.modelPrefab);
            string before = Snapshot();

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("インスタンスではありません")), Is.True, Joined(result.Conflicts));
            Assert.That(Snapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 既存の入れ物が空き枠より多ければ割り当てずに止める()
        {
            MakeLegacyContainer("legacy1", Prefab());
            MakeLegacyContainer("legacy2", Prefab());
            MakeLegacyContainer("legacy3", Prefab());
            string before = Snapshot();
            YakimaTankFieldLayout layout = LayoutWithSlots(
                new YakimaTankFieldSlot { Name = "X1", Team = YakimaTankFieldTeam.A, Position = new Vector2(-10f, -48f), Yaw = 0f },
                new YakimaTankFieldSlot { Name = "X2", Team = YakimaTankFieldTeam.B, Position = new Vector2(10f, 48f), Yaw = 180f });

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene, layout);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("空き枠")), Is.True, Joined(result.Conflicts));
            Assert.That(Snapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 枠が2台でも台数を固定せずに置ける()
        {
            YakimaTankFieldLayout layout = LayoutWithSlots(
                new YakimaTankFieldSlot { Name = "X1", Team = YakimaTankFieldTeam.A, Position = new Vector2(-10f, -48f), Yaw = 0f },
                new YakimaTankFieldSlot { Name = "X2", Team = YakimaTankFieldTeam.B, Position = new Vector2(10f, 48f), Yaw = 180f });

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene, layout);

            Assert.That(result.Succeeded, Is.True, result.Error + " " + Joined(result.Conflicts));
            Assert.That(result.SlotNames, Is.EqualTo(new[] { "X1", "X2" }));
            Assert.That(result.Vehicles, Has.Count.EqualTo(2));
            AssertRegistryOrder(result);
        }

        [Test]
        public void 枠が7台でも台数を固定せずに置ける()
        {
            YakimaTankFieldSlot[] slots = Enumerable.Range(0, 7).Select(i => new YakimaTankFieldSlot
            {
                Name = "S" + (i + 1),
                Team = YakimaTankFieldTeam.A,
                Position = new Vector2(-30f + i * 10f, -48f),
                Yaw = 0f
            }).ToArray();

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene, LayoutWithSlots(slots));

            Assert.That(result.Succeeded, Is.True, result.Error + " " + Joined(result.Conflicts));
            Assert.That(result.Vehicles, Has.Count.EqualTo(7));
            Assert.That(result.Panels, Has.Count.EqualTo(7));
            AssertRegistryOrder(result);
        }
        [Test]
        public void 枠が欠けた状態で競合があれば欠けた車両も作らない()
        {
            Assert.That(YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene).Succeeded, Is.True);
            Object.DestroyImmediate(SlotContainer("B3").gameObject);
            new GameObject("Extra").transform.SetParent(SlotContainer("A1"), false);
            string before = Snapshot();
            string placementId = _settings.placementId;

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(SlotContainer("B3"), Is.Null, "欠けた枠を作り直さない");
            Assert.That(Snapshot(), Is.EqualTo(before), "部分適用しない");
            Assert.That(_settings.placementId, Is.EqualTo(placementId), "設定も変えない");
        }

        [Test]
        public void 設定の配置IDの入れ物がなければ何も作らずに止める()
        {
            _settings.placementId = "gone";
            _settings.hasPlacement = true;

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("gone")), Is.True, Joined(result.Conflicts));
            Assert.That(Managed(), Is.Null, "管理用のルートも作らない");
        }

        [Test]
        public void 既存の単体配置が複数あれば階層順に空き枠へ引き継ぐ()
        {
            Transform first = MakeLegacyContainer("legacy1", Prefab());
            Transform second = MakeLegacyContainer("legacy2", Prefab());
            GameObject firstVehicle = first.GetChild(0).gameObject;
            GameObject secondVehicle = second.GetChild(0).gameObject;

            FieldVehiclePlacementResult result = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(result.Succeeded, Is.True, result.Error + " " + Joined(result.Conflicts));
            Assert.That(result.AdoptedCount, Is.EqualTo(2));
            Assert.That(result.CreatedCount, Is.EqualTo(4));
            Assert.That(result.Vehicles[0], Is.SameAs(firstVehicle), "階層順の 1 台目は A1");
            Assert.That(result.Vehicles[1], Is.SameAs(secondVehicle), "階層順の 2 台目は A2");
            AssertRegistryOrder(result);
        }

        [Test]
        public void 生成し直して再実行しても6台とパネルと一覧順が保たれる()
        {
            FieldVehiclePlacementResult first = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);
            Assert.That(first.Succeeded, Is.True, first.Error);
            Assert.That(YakimaTankSetupService.Generate(_settings).Succeeded, Is.True, "前提：生成し直せる");

            FieldVehiclePlacementResult second = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + Joined(second.Conflicts));
            Assert.That(second.CreatedCount, Is.EqualTo(0));
            Assert.That(second.Vehicles, Is.EqualTo(first.Vehicles), "車両は同じ物");
            Assert.That(second.Panels, Is.EqualTo(first.Panels), "パネルは同じ物");
            AssertRegistryOrder(second);
        }

        [Test]
        public void フィールドとリセットパネルを含む更新を2回しても2回目は変更なし()
        {
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True, "前提：フィールド");
            Assert.That(YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene).Succeeded, Is.True, "前提：F2");
            ResetPanelResult panel = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(panel.Succeeded, Is.True, panel.Error + " " + Joined(panel.Problems));

            FieldPlacementResult field = YakimaTankFieldPlacement.Ensure(_scene);
            FieldVehiclePlacementResult vehicles = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene);
            ResetPanelResult panelAgain = YakimaTankResetPanelPlacement.Ensure(_scene);

            Assert.That(field.Succeeded, Is.True, field.Error + " " + Joined(field.Conflicts));
            Assert.That(vehicles.Succeeded, Is.True, vehicles.Error + " " + Joined(vehicles.Conflicts));
            Assert.That(vehicles.Changes, Has.Count.EqualTo(1));
            Assert.That(vehicles.Changes[0], Does.Contain("変更なし"));
            Assert.That(panelAgain.Succeeded, Is.True, panelAgain.Error + " " + Joined(panelAgain.Problems));
            Assert.That(panelAgain.Created, Is.False);
            AssertRegistryOrder(vehicles);
        }

        [Test]
        public void 配置の枠を動かすと車両の開始姿勢も追随する()
        {
            YakimaTankFieldLayout before = LayoutWithSlots(
                new YakimaTankFieldSlot { Name = "X1", Team = YakimaTankFieldTeam.A, Position = new Vector2(-10f, -48f), Yaw = 0f });
            FieldVehiclePlacementResult first = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene, before);
            Assert.That(first.Succeeded, Is.True, first.Error);
            Vector3 position = SlotContainer("X1").position;

            YakimaTankFieldLayout after = LayoutWithSlots(
                new YakimaTankFieldSlot { Name = "X1", Team = YakimaTankFieldTeam.A, Position = new Vector2(-5f, -48f), Yaw = 0f });
            FieldVehiclePlacementResult second = YakimaTankFieldVehiclePlacement.Ensure(_settings, _scene, after);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + Joined(second.Conflicts));
            Assert.That(second.Vehicles[0], Is.SameAs(first.Vehicles[0]));
            Assert.That(Vector3.Distance(SlotContainer("X1").position, position), Is.EqualTo(5f).Within(Tolerance),
                "枠の移動分だけ車両も動く");
            AssertRegistryOrder(second);
        }

    }
}
