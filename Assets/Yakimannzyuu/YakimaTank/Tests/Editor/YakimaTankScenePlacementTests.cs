using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VRC.SDK3.Components;
using VRC.SDKBase.Network;
using VRC.Udon;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    public class YakimaTankScenePlacementTests
    {
        private const string BlueprintId = "wrld_00000000-0000-0000-0000-000000000000";

        private TestWorkspace _workspace;
        private YakimaTankSetupSettingsV0_8 _settings;
        private Scene _scene;
        private Transform _spawn;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _settings = _workspace.CreateSettings(_workspace.CreateModel());
            Assert.That(YakimaTankSetupService.Generate(_settings).Succeeded, Is.True);

            _scene = TestWorkspace.OpenEmptyScene();
            GameObject floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "Floor";
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(60f, 1f, 60f);
            var world = new GameObject("VRCWorld");
            _spawn = new GameObject("Spawn").transform;
            _spawn.SetParent(world.transform, false);
            _spawn.position = new Vector3(0f, 0f, -10f);
            world.AddComponent<VRCSceneDescriptor>().spawns = new[] { _spawn };
            SetBlueprintId(world, BlueprintId);
            new GameObject("Unmanaged").transform.position = new Vector3(5f, 1f, 5f);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            // 置いた車両のある間に UdonSharp の遅れた処理を走らせてから、シーンを置き換える。
            yield return TestWorkspace.WaitForDelayCalls();
            TestWorkspace.OpenEmptyScene();
            _workspace.Dispose();
        }

        private static Component PipelineManager(GameObject world)
        {
            return world.GetComponents<Component>().FirstOrDefault(c => c != null && c.GetType().Name == "PipelineManager");
        }

        private static void SetBlueprintId(GameObject world, string id)
        {
            // コードで VRCSceneDescriptor を足しても PipelineManager は付かないので、ワールドのシーンと同じ形にする。
            // 型は SDK の DLL にあり、テストのアセンブリから参照しないので名前で探す。
            Component pipeline = PipelineManager(world);
            if (pipeline == null)
            {
                System.Type type = TypeCache.GetTypesDerivedFrom<MonoBehaviour>().Single(t => t.Name == "PipelineManager");
                pipeline = world.AddComponent(type);
            }

            var serialized = new SerializedObject(pipeline);
            serialized.FindProperty("blueprintId").stringValue = id;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static string GetBlueprintId(GameObject world)
        {
            return new SerializedObject(PipelineManager(world)).FindProperty("blueprintId").stringValue;
        }

        private GameObject Root(string name)
        {
            return _scene.GetRootGameObjects().Single(g => g.name == name);
        }

        private int VehicleCount()
        {
            return _scene.GetRootGameObjects()
                .SelectMany(g => g.GetComponentsInChildren<UdonBehaviour>(true))
                .Count(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankVehicle));
        }

        [UnityTest]
        public IEnumerator 既存の配置を保って壁の内側に南北各三台を置き再更新できる()
        {
            var second = _workspace.CreateSettings(_settings.modelPrefab, "Second");
            second.outputPrefabPath = _settings.outputPrefabPath;
            var first = YakimaTankScenePlacement.Place(_settings, _scene);
            var other = YakimaTankScenePlacement.Place(second, _scene);
            Assert.That(other.Succeeded, Is.True, other.Error);
            var field = YakimaTankFieldPlacement.Ensure(_scene);
            Assert.That(field.Succeeded, Is.True, field.Error);
            var before = _settings.placementPosition;
            var fleet = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);
            Assert.That(fleet.Succeeded, Is.True, fleet.Error);
            Assert.That(VehicleCount(), Is.EqualTo(6));
            Assert.That(_settings.placementPosition, Is.EqualTo(before));
            string path = _workspace.Folder + "/Six.unity";
            Assert.That(EditorSceneManager.SaveScene(_scene, path), Is.True);
            fleet.CommitFieldSettings();
            Assert.That(first.Instance, Is.SameAs(fleet.Instance));
            Assert.That(other.Instance.transform.position, Is.EqualTo(second.placementPosition));
            var vehicles = YakimaTankSceneRegistry.FindVehicles(_scene);
            foreach (var slot in YakimaTankFieldLayout.CreateDefault().Slots)
            {
                var car = vehicles.Single(v =>
                {
                    Vector3 local = field.Field.transform.InverseTransformPoint(v.transform.position);
                    return Vector2.Distance(new Vector2(local.x, local.z), slot.Position) < 0.001f;
                });
                Assert.That(Quaternion.Angle(car.transform.rotation, field.Rotation * Quaternion.Euler(0, slot.Yaw, 0)), Is.LessThan(0.01f));
            }
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
            AssertFleetSlotOrder(YakimaTankFieldLayout.CreateDefault());
            var repeat = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);
            Assert.That(repeat.Succeeded, Is.True, repeat.Error);
            Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene), Is.EqualTo(vehicles));
            string[] ids = ManagedRoot().GetComponentsInChildren<Transform>(true)
                .Select(t => GlobalObjectId.GetGlobalObjectIdSlow(t.gameObject).ToString()).ToArray();
            string firstPath = AssetDatabase.GetAssetPath(_settings);
            string secondPath = AssetDatabase.GetAssetPath(second);
            yield return TestWorkspace.WaitForDelayCalls();
            _scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            _settings = AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(firstPath);
            second = AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(secondPath);
            var reload = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);
            Assert.That(reload.Succeeded, Is.True, reload.Error);
            Assert.That(reload.Changes, Is.Empty);
            Assert.That(VehicleCount(), Is.EqualTo(6));
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
            AssertFleetSlotOrder(YakimaTankFieldLayout.CreateDefault());
            Assert.That(ManagedRoot().GetComponentsInChildren<Transform>(true)
                    .Select(t => GlobalObjectId.GetGlobalObjectIdSlow(t.gameObject).ToString()),
                Is.EqualTo(ids), "作り直さず同じ物");
            reload.Instance.transform.parent.position += Vector3.right;
            Assert.That(YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene).Succeeded, Is.False);
        }

        [Test]
        public void 初回はSpawnの前方の床の上に置き位置を設定に保存する()
        {
            PlacementResult result = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(result.Succeeded, Is.True, result.Error);
            Assert.That(result.Created, Is.True);
            Assert.That(_settings.hasPlacement, Is.True);
            Assert.That(_settings.placementId, Is.Not.Empty);
            Assert.That(_settings.placementPosition.z, Is.GreaterThan(_spawn.position.z + 3f), "Spawn の前方");
            Assert.That(_settings.placementPosition.y, Is.InRange(0f, 1f), "床の上");
            Transform container = Root(YakimaTankScenePlacement.RootName).transform.Find(YakimaTankScenePlacement.ContainerName(_settings.placementId));
            Assert.That(container.childCount, Is.EqualTo(1));
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(container.GetChild(0).gameObject),
                Is.SameAs(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath)));
        }

        [Test]
        public void 同期形式3の記録がない生成Prefabは旧形式として配置とシーンの確かめで止める()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            Assert.That(YakimaTankGenerationPlan.HasSyncFormat3Record(prefab), Is.True, "生成直後は記録がある（判定にならない）");
            AssetDatabase.SetLabels(prefab, AssetDatabase.GetLabels(prefab)
                .Where(label => label != YakimaTankGenerationPlan.SyncFormat3Label).ToArray());

            PlacementResult result = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("同期形式3")), Is.True, string.Join(" / ", result.Conflicts));
            Assert.That(VehicleCount(), Is.EqualTo(0), "止めたのに置いた");

            // 既に置かれた車両も、記録がなければビルド前の確かめで止める。
            PrefabUtility.InstantiatePrefab(prefab, _scene);
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("同期形式3")), Is.True);
        }

        private const string InstanceValueProblem = "配置した車両の値が生成 Prefab と合いません";

        private static UdonBehaviour UdonOf(GameObject root, System.Type type)
        {
            return root.GetComponentsInChildren<UdonBehaviour>(true).Single(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == type);
        }

        private static void SetSerialized(Object target, string path, System.Action<SerializedProperty> set)
        {
            var serialized = new SerializedObject(target);
            set(serialized.FindProperty(path));
            serialized.ApplyModifiedProperties();
        }

        /// <summary>
        /// 生成 Prefab はラベルのある形式3のまま、シーンのインスタンスだけを上書きする。
        /// Udon 側は、インスペクターで値を変えたときと同じく U# の C# 側から写して上書きにする。
        /// </summary>
        private void OverrideInstance(GameObject instance, string kind)
        {
            UdonBehaviour syncUdon = UdonOf(instance, typeof(YakimaTankVehicleSync));
            var sync = (YakimaTankVehicleSync)UdonSharpEditorUtility.GetProxyBehaviour(syncUdon);
            const int old = YakimaTankVehicleSync.SyncFormat - 1;
            switch (kind)
            {
                case "Udonの同期形式":
                    SetSerialized(sync, nameof(YakimaTankVehicleSync.syncFormat), p => p.intValue = old);
                    UdonSharpEditorUtility.CopyProxyToUdon(sync);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(syncUdon);
                    SetSerialized(sync, nameof(YakimaTankVehicleSync.syncFormat), p => p.intValue = YakimaTankVehicleSync.SyncFormat);
                    Assert.That(syncUdon.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleSync.syncFormat), out byte written) && written == old, Is.True,
                        "前提：Udon 側だけが旧形式");
                    break;
                case "CSharpの同期形式":
                    SetSerialized(sync, nameof(YakimaTankVehicleSync.syncFormat), p => p.intValue = old);
                    break;
                case "Lifeの同期形式":
                    SetSerialized(UdonSharpEditorUtility.GetProxyBehaviour(UdonOf(instance, typeof(YakimaTankLife))), nameof(YakimaTankLife.syncFormat),
                        p => p.intValue = YakimaTankLife.SyncFormat - 1);
                    break;
                case "プログラムの参照":
                    Object weaponProgram = new SerializedObject(UdonOf(instance, typeof(YakimaTankWeaponSync))).FindProperty("serializedProgramAsset").objectReferenceValue;
                    SetSerialized(UdonOf(instance, typeof(YakimaTankLife)), "serializedProgramAsset", p => p.objectReferenceValue = weaponProgram);
                    break;
                case "車両の外への参照":
                    var outside = Root("Unmanaged").AddComponent<Rigidbody>();
                    SetSerialized(sync, nameof(YakimaTankVehicleSync.body), p => p.objectReferenceValue = outside);
                    break;
                default:
                    Assert.Fail("知らない上書き: " + kind);
                    break;
            }
        }

        [TestCase("Udonの同期形式")]
        [TestCase("CSharpの同期形式")]
        [TestCase("Lifeの同期形式")]
        [TestCase("プログラムの参照")]
        [TestCase("車両の外への参照")]
        public void 配置インスタンスの上書きで旧形式の値か古い参照を持つ車両は配置とシーンの確かめとビルド前の確かめで止める(string kind)
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(first.Succeeded, Is.True, first.Error);
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, "前提：上書きのない配置は通る");
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            Assert.That(YakimaTankGenerationPlan.HasSyncFormat3Record(prefab), Is.True, "前提：参照元の Prefab は形式3の記録を持つ");

            OverrideInstance(first.Instance, kind);

            List<string> problems = YakimaTankSceneRegistry.Check(_scene);
            Assert.That(problems.Any(p => p.Contains(InstanceValueProblem)), Is.True, string.Join(" / ", problems));

            PlacementResult again = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(again.Succeeded, Is.False, "単体配置");
            Assert.That(again.Conflicts.Any(c => c.Contains(InstanceValueProblem)), Is.True, string.Join(" / ", again.Conflicts));
            Assert.That(VehicleCount(), Is.EqualTo(1), "止めたのに置いた");

            LogAssert.Expect(LogType.Error, new Regex(InstanceValueProblem));
            Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.False, "ビルド前");
        }

        [Test]
        public void 配置インスタンスで調整値だけを上書きし車両の中を指したままの配置はシーンの確かめとビルド前の確かめを通す()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(first.Succeeded, Is.True, first.Error);
            UdonBehaviour syncUdon = UdonOf(first.Instance, typeof(YakimaTankVehicleSync));
            var sync = (YakimaTankVehicleSync)UdonSharpEditorUtility.GetProxyBehaviour(syncUdon);

            // インスペクターで調整値を変えたときと同じく、C# 側を変えて Udon 側へ写し、上書きとして記録する。
            SetSerialized(sync, nameof(YakimaTankVehicleSync.sendInterval), p => p.floatValue = sync.sendInterval + 0.05f);
            SetSerialized(sync, nameof(YakimaTankVehicleSync.contactPushStrength), p => p.floatValue = sync.contactPushStrength + 1f);
            UdonSharpEditorUtility.CopyProxyToUdon(sync);
            PrefabUtility.RecordPrefabInstancePropertyModifications(syncUdon);
            Assert.That(PrefabUtility.GetPropertyModifications(first.Instance).Any(m => m.target == PrefabUtility.GetCorrespondingObjectFromSource(syncUdon)),
                Is.True, "前提：Udon 側に上書きの記録がある");

            List<string> problems = YakimaTankSceneRegistry.Check(_scene);
            Assert.That(problems, Is.Empty, string.Join(" / ", problems));
            Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.True, "ビルド前");
        }

        [Test]
        public void 六台配置で既存の車両が配置インスタンスの上書きで旧形式の値を持てば変えずに止める()
        {
            var second = _workspace.CreateSettings(_settings.modelPrefab, "Second");
            second.outputPrefabPath = _settings.outputPrefabPath;
            Assert.That(YakimaTankScenePlacement.Place(_settings, _scene).Succeeded, Is.True);
            var field = YakimaTankFieldPlacement.Ensure(_scene);
            Assert.That(field.Succeeded, Is.True, field.Error);
            var fleet = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);
            Assert.That(fleet.Succeeded, Is.True, fleet.Error);
            Assert.That(VehicleCount(), Is.EqualTo(6));
            fleet.CommitFieldSettings();
            var unchanged = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);
            Assert.That(unchanged.Succeeded, Is.True, "前提：上書きがなければ再配置は通る: " + unchanged.Error + " / " + string.Join(" / ", unchanged.Conflicts));

            GameObject overridden = YakimaTankSceneRegistry.FindVehicles(_scene).Last().gameObject;
            Assert.That(overridden, Is.Not.SameAs(fleet.Instance), "前提：単体配置した車両とは別の 1 台");
            OverrideInstance(overridden, "CSharpの同期形式");

            var repeat = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);
            Assert.That(repeat.Succeeded, Is.False);
            Assert.That(repeat.Conflicts.Any(c => c.Contains(InstanceValueProblem)), Is.True, string.Join(" / ", repeat.Conflicts));
            Assert.That(VehicleCount(), Is.EqualTo(6), "止めたのに置き直した");
        }

        [Test]
        public void 演出の素材が空の設定を読み直して生成した車両も配置でき置いた車両の走行の演出は置いた車両の中を指す()
        {
            _settings = TestWorkspace.Reload(_settings);
            Assert.That(new Object[]
            {
                _settings.engineLoopClip, _settings.fireClip, _settings.muzzleFlashPrefab, _settings.impactEffectPrefab, _settings.destroyedEffectPrefab,
                _settings.destroyedBurstPrefab, _settings.leftTrackTarget, _settings.rightTrackTarget, _settings.leftTrackClip, _settings.rightTrackClip
            }.All(asset => asset == null), Is.True, "前提：演出の素材が空");
            Assert.That(_settings.leftExtraWheels.Concat(_settings.rightExtraWheels), Is.Empty, "前提：回すだけの輪がない");
            SetupResult generated = YakimaTankSetupService.Generate(_settings);
            Assert.That(generated.Succeeded, Is.True, generated.Error);

            PlacementResult result = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(result.Succeeded, Is.True, result.Error);
            Transform vehicle = Root(YakimaTankScenePlacement.RootName).transform.Find(YakimaTankScenePlacement.ContainerName(_settings.placementId)).GetChild(0);
            UdonBehaviour effects = vehicle.GetComponentsInChildren<UdonBehaviour>(true)
                .Single(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankVehicleEffects));
            Assert.That(effects.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleEffects.root), out Transform root) && root == vehicle, Is.True, "ルート");
            Assert.That(effects.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleEffects.leftRoadWheels), out Transform[] wheels) &&
                        wheels.Length == _settings.leftWheels.Length && wheels.All(w => w != null && w.IsChildOf(vehicle)), Is.True, "左の転輪");
        }

        [Test]
        public void 初回の高さは伸びきった転輪の下端を床のすぐ上にする()
        {
            YakimaTankScenePlacement.Place(_settings, _scene);

            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            float wheelBottom = prefab.GetComponentsInChildren<WheelCollider>(true)
                .Min(w => prefab.transform.InverseTransformPoint(w.transform.position).y - w.suspensionDistance - w.radius);
            float gap = _settings.placementPosition.y + wheelBottom;
            Assert.That(gap, Is.InRange(0f, 0.1f), "床（高さ 0）から転輪の下端までの隙間");
        }

        [Test]
        public void 初回の位置にほかのコライダーがあれば車両の長さだけ前へずらす()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            Assert.That(YakimaTankBounds.TryGetLocalBounds(prefab.transform, prefab.transform, out Bounds bounds), Is.True);
            float length = Mathf.Max(bounds.size.z, bounds.size.x);
            float firstZ = _spawn.position.z + length * 0.5f + YakimaTankScenePlacement.SpawnMargin;
            GameObject obstacle = GameObject.CreatePrimitive(PrimitiveType.Cube);
            obstacle.transform.position = new Vector3(0f, 1f, firstZ);
            obstacle.transform.localScale = new Vector3(3f, 2f, 2f);

            PlacementResult result = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(result.Succeeded, Is.True, result.Error);
            Assert.That(_settings.placementPosition.z, Is.EqualTo(firstZ + length).Within(0.01f));
        }

        [Test]
        public void Spawnの上に屋根があっても屋根の上ではなくSpawnと同じ高さの床に置く()
        {
            GameObject roof = GameObject.CreatePrimitive(PrimitiveType.Cube);
            roof.name = "Roof";
            roof.transform.position = new Vector3(0f, 4f, 0f);
            roof.transform.localScale = new Vector3(60f, 0.5f, 60f);

            PlacementResult result = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(result.Succeeded, Is.True, result.Error);
            Assert.That(_settings.placementPosition.y, Is.InRange(0f, 1f), "床の上（屋根の上面は 4.25 m）");
        }

        [Test]
        public void 入れ物の中が生成Prefabのインスタンスでなければ変えずに止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = first.Instance.transform.parent;
            Object.DestroyImmediate(first.Instance);
            new GameObject("Replaced").transform.SetParent(container, false);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("インスタンスではありません")), Is.True, string.Join(" / ", second.Conflicts));
            Assert.That(container.childCount, Is.EqualTo(1));
            Assert.That(container.GetChild(0).name, Is.EqualTo("Replaced"));
        }

        [Test]
        public void 配置はシーンを保存しない()
        {
            string scenePath = _workspace.Folder + "/Placement.unity";
            Assert.That(EditorSceneManager.SaveScene(_scene, scenePath), Is.True);
            string before = TestWorkspace.Hash(scenePath);

            PlacementResult result = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(result.Succeeded, Is.True, result.Error);
            Assert.That(_scene.isDirty, Is.True, "変更がシーンに入っていない（判定にならない）");
            Assert.That(TestWorkspace.Hash(scenePath), Is.EqualTo(before));
        }

        [Test]
        public void 二回更新しても車両は1台で配置IDと位置と外からの参照が保たれる()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Vector3 position = _settings.placementPosition;
            var holder = new GameObject("Holder");
            var constraint = holder.AddComponent<LookAtConstraint>();
            constraint.AddSource(new ConstraintSource { sourceTransform = first.Instance.transform, weight = 1f });

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + string.Join(" / ", second.Conflicts));
            Assert.That(second.Created, Is.False);
            Assert.That(second.PlacementId, Is.EqualTo(first.PlacementId));
            Assert.That(second.Instance, Is.SameAs(first.Instance));
            Assert.That(_settings.placementPosition, Is.EqualTo(position));
            Assert.That(VehicleCount(), Is.EqualTo(1));
            Assert.That(constraint.GetSource(0).sourceTransform, Is.SameAs(first.Instance.transform));
        }

        [Test]
        public void 管理の外のオブジェクトとBlueprintIDは変えない()
        {
            Vector3 unmanaged = Root("Unmanaged").transform.position;
            Vector3 spawn = _spawn.position;

            YakimaTankScenePlacement.Place(_settings, _scene);
            YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(Root("Unmanaged").transform.position, Is.EqualTo(unmanaged));
            Assert.That(_spawn.position, Is.EqualTo(spawn));
            Assert.That(GetBlueprintId(Root("VRCWorld")), Is.EqualTo(BlueprintId));
            Assert.That(_scene.GetRootGameObjects().Select(g => g.name),
                Is.EquivalentTo(new[] { "Floor", "VRCWorld", "Unmanaged", YakimaTankScenePlacement.RootName }));
        }

        [Test]
        public void 入れ物が手で動かされていたら変えずに止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = first.Instance.transform.parent;
            container.position += Vector3.right;
            Vector3 moved = container.position;

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts, Is.Not.Empty);
            Assert.That(container.position, Is.EqualTo(moved));
        }

        [Test]
        public void 入れ物の大きさが手で変えられていたら変えずに止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = first.Instance.transform.parent;
            container.localScale = Vector3.one * 2f;

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("大きさ")), Is.True, string.Join(" / ", second.Conflicts));
            Assert.That(container.localScale, Is.EqualTo(Vector3.one * 2f));
        }

        [Test]
        public void 車両の大きさが手で変えられていたら変えずに止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            first.Instance.transform.localScale = Vector3.one * 2f;
            PrefabUtility.RecordPrefabInstancePropertyModifications(first.Instance.transform);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("大きさ")), Is.True, string.Join(" / ", second.Conflicts));
        }

        [Test]
        public void インスタンスに手で加えた変更があれば変えずに止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            WheelCollider wheel = first.Instance.GetComponentsInChildren<WheelCollider>(true).First();
            wheel.radius = 1.5f;
            PrefabUtility.RecordPrefabInstancePropertyModifications(wheel);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("手で変えた")), Is.True);
            Assert.That(wheel.radius, Is.EqualTo(1.5f));
        }

        [Test]
        public void インスタンスから手で消したオブジェクトがあれば変えずに止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Transform turret = first.Instance.transform.Find(YakimaTankSetupService.ModelName + "/Hull/Turret");
            Assert.That(turret, Is.Not.Null, "消す対象がない（判定にならない）");
            Object.DestroyImmediate(turret.gameObject);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("消したオブジェクト")), Is.True, string.Join(" / ", second.Conflicts));
        }

        [Test]
        public void 車両のUdonSharpの部品に手で加えた変更も止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            YakimaTankVehicle vehicle = first.Instance.GetComponent<YakimaTankVehicle>();
            vehicle.mass = 1f;
            PrefabUtility.RecordPrefabInstancePropertyModifications(vehicle);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains(nameof(YakimaTankVehicle))), Is.True);
        }

        private static UdonBehaviour VehicleUdon(GameObject root)
        {
            return root.GetComponents<UdonBehaviour>().Single(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankVehicle));
        }

        [Test]
        public void UdonSharpがスクリプトに合わせて直した同期方式の上書きは手の変更とみなさない()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);

            // 版を上げる前の生成 Prefab（車両の Udon が None）を置いたシーンで、U# がスクリプトの指定（Manual）に合わせてインスタンスの側を直した状態を作る。
            GameObject contents = PrefabUtility.LoadPrefabContents(_settings.outputPrefabPath);
            VehicleUdon(contents).SyncMethod = VRC.SDKBase.Networking.SyncType.None;
            PrefabUtility.SaveAsPrefabAsset(contents, _settings.outputPrefabPath);
            PrefabUtility.UnloadPrefabContents(contents);
            UdonBehaviour instance = VehicleUdon(first.Instance);
            instance.SyncMethod = VRC.SDKBase.Networking.SyncType.Manual;
            PrefabUtility.RecordPrefabInstancePropertyModifications(instance);
            Assert.That(PrefabUtility.GetObjectOverrides(first.Instance).Any(o => o.instanceObject == instance), Is.True, "同期方式の上書きがない（判定にならない）");

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + string.Join(" / ", second.Conflicts));
        }

        [Test]
        public void スクリプトの指定と違う同期方式の上書きは手の変更として止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            UdonBehaviour instance = VehicleUdon(first.Instance);
            instance.SyncMethod = VRC.SDKBase.Networking.SyncType.Continuous;
            PrefabUtility.RecordPrefabInstancePropertyModifications(instance);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("手で変えた")), Is.True, string.Join(" / ", second.Conflicts));
        }

        private YakimaTankVehicleSync SyncOf(GameObject vehicleRoot)
        {
            return YakimaTankSceneRegistry.FindVehicles(_scene).Single(v => v.gameObject == vehicleRoot);
        }

        [Test]
        public void 配置するとシーンの車両の一覧が管理用のルートの下に作られ置いた車両が入る()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);

            YakimaTankVehicleRegistry registry = YakimaTankSceneRegistry.FindRegistries(_scene).Single();
            Assert.That(registry.transform.parent, Is.SameAs(Root(YakimaTankScenePlacement.RootName).transform));
            Assert.That(registry.vehicles, Is.EqualTo(new[] { SyncOf(first.Instance) }));
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
            Assert.That(first.Changes.Any(c => c.Contains(YakimaTankSceneRegistry.RegistryName)), Is.True);
        }

        [Test]
        public void 手で置いた2台目は一覧の更新で入り2回更新しても一覧は1つ()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            var manual = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), _scene);
            manual.transform.position = new Vector3(8f, 0f, 0f);
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("入っていない")), Is.True, "手で置いた車両が漏れとして見つからない");

            Assert.That(YakimaTankSceneRegistry.Rebuild(_scene), Is.True);
            Assert.That(YakimaTankSceneRegistry.Rebuild(_scene), Is.False, "同じなら書かない");

            Assert.That(YakimaTankSceneRegistry.FindRegistries(_scene), Has.Count.EqualTo(1));
            Assert.That(YakimaTankSceneRegistry.FindRegistries(_scene).Single().vehicles, Is.EquivalentTo(new[] { SyncOf(first.Instance), SyncOf(manual) }));
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
        }

        [Test]
        public void 一覧の重複と消えた車両と漏れを見つける()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            YakimaTankVehicleRegistry registry = YakimaTankSceneRegistry.FindRegistries(_scene).Single();
            YakimaTankVehicleSync sync = SyncOf(first.Instance);

            registry.vehicles = new[] { sync, sync, null };
            var problems = YakimaTankSceneRegistry.Check(_scene);
            Assert.That(problems.Any(p => p.Contains("2 回以上")), Is.True, string.Join(" / ", problems));
            Assert.That(problems.Any(p => p.Contains("消えた車両")), Is.True, string.Join(" / ", problems));

            registry.vehicles = new YakimaTankVehicleSync[0];
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("入っていない")), Is.True);
        }

        [Test]
        public void 一覧が実際の車両と合わなければビルドの前の確かめがビルドを止める()
        {
            YakimaTankScenePlacement.Place(_settings, _scene);
            PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), _scene);

            LogAssert.Expect(LogType.Error, new Regex("シーンの車両の一覧"));
            Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.False);

            YakimaTankSceneRegistry.Rebuild(_scene);
            Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.True);
        }

        /// <summary>同じ生成 Prefab を、違う位置と向きで count 台置く設定。1 台目は SetUp の設定。</summary>
        private List<YakimaTankSetupSettingsV0_8> SettingsAtPoses(int count)
        {
            var all = new List<YakimaTankSetupSettingsV0_8> { _settings };
            for (int i = 1; i < count; i++)
            {
                all.Add(_workspace.CreateSettings(_settings.modelPrefab, "Settings" + i));
            }

            for (int i = 0; i < count; i++)
            {
                all[i].hasPlacement = true;
                all[i].placementPosition = new Vector3(-20f + 8f * i, 0.4f, 5f + 6f * (i % 2));
                all[i].placementRotation = new Vector3(0f, 25f + 50f * i, 0f);
                Assert.That(all[i].outputPrefabPath, Is.EqualTo(_settings.outputPrefabPath), "同じ生成 Prefab ではない（判定にならない）");
                TestWorkspace.Save(all[i]);
            }

            return all;
        }

        /// <summary>一覧の順に、車両の入れ物と、開始姿勢と、車体の位置と向きが、置いたときのままか。</summary>
        private void AssertSpawnPoses(List<(string container, Vector3 position, Quaternion rotation)> expected, string when)
        {
            YakimaTankVehicleSync[] listed = YakimaTankSceneRegistry.FindRegistries(_scene).Single().vehicles;
            Assert.That(listed.Select(sync => sync.transform.parent.name), Is.EqualTo(expected.Select(e => e.container)), when + "：一覧の順番と台数");
            Assert.That(VehicleCount(), Is.EqualTo(expected.Count), when + "：シーンの車両の台数");
            for (int i = 0; i < expected.Count; i++)
            {
                YakimaTankVehicle vehicle = listed[i].vehicle;
                Assert.That(vehicle.hasSpawnPose, Is.True, $"{when}：{i} 台目の開始姿勢の記録");
                Assert.That(Vector3.Distance(vehicle.spawnPosition, expected[i].position), Is.LessThan(1e-4f), $"{when}：{i} 台目の開始位置");
                Assert.That(Quaternion.Angle(vehicle.spawnRotation, expected[i].rotation), Is.LessThan(0.01f), $"{when}：{i} 台目の開始の向き");
                Assert.That(Vector3.Distance(vehicle.body.transform.position, expected[i].position), Is.LessThan(1e-4f), $"{when}：{i} 台目の車体の位置");
                Assert.That(Quaternion.Angle(vehicle.body.transform.rotation, expected[i].rotation), Is.LessThan(0.01f), $"{when}：{i} 台目の車体の向き");
            }
        }

        /// <summary>保存したシーンを開き直す。U# の遅れた処理を前のシーンの車両がある間に走らせてから置き換える（TearDown と同じ）。</summary>
        private IEnumerator Reopen(string scenePath)
        {
            yield return TestWorkspace.WaitForDelayCalls();
            _scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        }

        [UnityTest]
        public IEnumerator 同じPrefabを違う位置と向きで置くと各車両に開始姿勢が記録され保存と再読込と再生成2回で位置と回転と順番と台数が変わらない([Values(2, 6)] int count)
        {
            List<YakimaTankSetupSettingsV0_8> all = SettingsAtPoses(count);
            foreach (YakimaTankSetupSettingsV0_8 settings in all)
            {
                PlacementResult placed = YakimaTankScenePlacement.Place(settings, _scene);
                Assert.That(placed.Succeeded, Is.True, placed.Error);
                Assert.That(placed.Created, Is.True);
            }

            // 設定は、シーンを Single で開き直すと解放されることがあるので、比べる値とパスを先に取っておく。
            List<(string, Vector3, Quaternion)> expected = all
                .Select(s => (YakimaTankScenePlacement.ContainerName(s.placementId), s.placementPosition, Quaternion.Euler(s.placementRotation)))
                .ToList();
            string[] paths = all.Select(AssetDatabase.GetAssetPath).ToArray();
            AssertSpawnPoses(expected, "置いた直後");
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);

            string scenePath = _workspace.Folder + "/SpawnPose.unity";
            Assert.That(EditorSceneManager.SaveScene(_scene, scenePath), Is.True);
            yield return Reopen(scenePath);
            AssertSpawnPoses(expected, "保存と再読込の後");

            for (int round = 1; round <= 2; round++)
            {
                SetupResult generated = YakimaTankSetupService.Generate(AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(paths[0]));
                Assert.That(generated.Succeeded, Is.True, generated.Error);
                foreach (string path in paths)
                {
                    PlacementResult again = YakimaTankScenePlacement.Place(AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(path), _scene);
                    Assert.That(again.Succeeded, Is.True, $"再生成 {round} 回目の更新：{again.Error} {string.Join(" / ", again.Conflicts)}");
                    Assert.That(again.Created, Is.False);
                }

                AssertSpawnPoses(expected, $"再生成 {round} 回目の更新の後");
                Assert.That(EditorSceneManager.SaveScene(_scene), Is.True);
                yield return Reopen(scenePath);
                AssertSpawnPoses(expected, $"再生成 {round} 回目の保存と再読込の後");
            }

            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
        }

        /// <summary>開始姿勢を Prefab の値に戻す。開始姿勢を記録する前の版で置いた車両と同じ状態。</summary>
        private static void RevertSpawnPose(GameObject vehicleRoot)
        {
            var serialized = new SerializedObject(vehicleRoot.GetComponent<YakimaTankVehicle>());
            foreach (string name in new[] { nameof(YakimaTankVehicle.hasSpawnPose), nameof(YakimaTankVehicle.spawnPosition), nameof(YakimaTankVehicle.spawnRotation) })
            {
                PrefabUtility.RevertPropertyOverride(serialized.FindProperty(name), InteractionMode.AutomatedAction);
            }

            Assert.That(vehicleRoot.GetComponent<YakimaTankVehicle>().hasSpawnPose, Is.False, "開始姿勢が消えていない（判定にならない）");
        }

        [Test]
        public void 開始姿勢のない前からの車両は置き直さずに配置の更新で今の位置と向きが記録される()
        {
            _settings.hasPlacement = true;
            _settings.placementPosition = new Vector3(6f, 0.4f, 8f);
            _settings.placementRotation = new Vector3(0f, 135f, 0f);
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            RevertSpawnPose(first.Instance);
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("開始姿勢が記録されていません")), Is.True, "開始姿勢の欠損を見つけない");

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + string.Join(" / ", second.Conflicts));
            Assert.That(second.Created, Is.False);
            Assert.That(second.Instance, Is.SameAs(first.Instance));
            Assert.That(second.Changes.Any(c => c.Contains("開始姿勢")), Is.True, string.Join(" / ", second.Changes));
            AssertSpawnPoses(new List<(string, Vector3, Quaternion)>
            {
                (YakimaTankScenePlacement.ContainerName(_settings.placementId), new Vector3(6f, 0.4f, 8f), Quaternion.Euler(0f, 135f, 0f))
            }, "更新の後");
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
        }

        [Test]
        public void 開始姿勢の欠損と今の位置とのずれはビルドの前の確かめがビルドを止め一覧の更新で今の位置に記録し直す()
        {
            YakimaTankScenePlacement.Place(_settings, _scene);
            var manual = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), _scene);
            manual.transform.SetPositionAndRotation(new Vector3(12f, 0.4f, 6f), Quaternion.Euler(0f, -60f, 0f));
            YakimaTankSceneRegistry.Update(_scene);
            RevertSpawnPose(manual);

            LogAssert.Expect(LogType.Error, new Regex("開始姿勢が記録されていません"));
            Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.False, "欠損でビルドを止めない");

            List<string> changes = YakimaTankSceneRegistry.Update(_scene);
            Assert.That(changes.Any(c => c.Contains("開始姿勢") && c.Contains(manual.name)), Is.True, string.Join(" / ", changes));
            Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.True);

            manual.transform.SetPositionAndRotation(new Vector3(15f, 0.4f, 6f), Quaternion.Euler(0f, -30f, 0f));
            LogAssert.Expect(LogType.Error, new Regex("今の位置"));
            Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.False, "手で動かした後の古い開始姿勢でビルドを止めない");

            YakimaTankSceneRegistry.Update(_scene);
            YakimaTankVehicle vehicle = manual.GetComponent<YakimaTankVehicle>();
            Assert.That(Vector3.Distance(vehicle.spawnPosition, new Vector3(15f, 0.4f, 6f)), Is.LessThan(1e-4f));
            Assert.That(Quaternion.Angle(vehicle.spawnRotation, Quaternion.Euler(0f, -30f, 0f)), Is.LessThan(0.01f));
            Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.True);
            Assert.That(YakimaTankSceneRegistry.Update(_scene), Is.Empty, "同じなら書かない");
        }

        [Test]
        public void 開始姿勢を手で書き換えても配置の更新は止めずに車体の位置と向きで記録し直す()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            var serialized = new SerializedObject(first.Instance.GetComponent<YakimaTankVehicle>());
            serialized.FindProperty(nameof(YakimaTankVehicle.spawnPosition)).vector3Value = _settings.placementPosition + new Vector3(5f, 0f, 0f);
            serialized.ApplyModifiedProperties();
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("今の位置")), Is.True, "書き換えた開始姿勢を見つけない");

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + string.Join(" / ", second.Conflicts));
            AssertSpawnPoses(new List<(string, Vector3, Quaternion)>
            {
                (YakimaTankScenePlacement.ContainerName(_settings.placementId), _settings.placementPosition, Quaternion.Euler(_settings.placementRotation))
            }, "更新の後");
        }

        [Test]
        public void 車両の同期が自分の車体を指していなければ一覧の確かめで見つける()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            var other = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), _scene);
            other.transform.position = new Vector3(20f, 0f, 20f);
            YakimaTankSceneRegistry.Update(_scene);
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, "前提：一覧と開始姿勢が合っている");
            YakimaTankVehicleSync sync = SyncOf(first.Instance);

            sync.vehicle = other.GetComponent<YakimaTankVehicle>();
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("自分の車体") && p.Contains(YakimaTankScenePlacement.ContainerName(_settings.placementId))),
                Is.True, "別の車両の車体");

            sync.vehicle = null;
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("自分の車体")), Is.True, "車体の指定がない");
        }

        [Test]
        public void 開始姿勢は編集中は車両のUdonに写さず上書きも作らずPlayとビルドのときにUdonSharpが写す()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            UdonBehaviour udon = VehicleUdon(first.Instance);
            Assert.That(PrefabUtility.GetObjectOverrides(first.Instance).Any(o => o.instanceObject == udon), Is.False,
                "車両の Udon に上書きがある（再生成の値がインスタンスに入らなくなる）");

            // U# は、Play とビルドの前処理（PostProcessScene）で、シーンの全部の U# の部品にこれを呼ぶ。
            UdonSharpEditorUtility.CopyProxyToUdon(first.Instance.GetComponent<YakimaTankVehicle>(), ProxySerializationPolicy.All);

            Assert.That(udon.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicle.hasSpawnPose), out bool has) && has, Is.True);
            Assert.That(udon.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicle.spawnPosition), out Vector3 position) &&
                        Vector3.Distance(position, _settings.placementPosition) < 1e-4f, Is.True, "開始位置");
            Assert.That(udon.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicle.spawnRotation), out Quaternion rotation) &&
                        Quaternion.Angle(rotation, Quaternion.Euler(_settings.placementRotation)) < 0.01f, Is.True, "開始の向き");
        }

        private VRCSceneDescriptor Descriptor => Root("VRCWorld").GetComponent<VRCSceneDescriptor>();

        /// <summary>0.2.0 でビルドしたシーンのように、車両のルートに同期の Udon を足す前の型（UdonBehaviour 1 つ）を記録した Network ID を入れる。</summary>
        private void RecordOldNetworkIds(GameObject vehicle)
        {
            GameObject seat = vehicle.GetComponentsInChildren<VRCStation>(true).Single().gameObject;
            GameObject boarding = vehicle.GetComponentsInChildren<UdonBehaviour>(true)
                .Single(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankBoarding)).gameObject;
            Descriptor.NetworkIDCollection = new List<NetworkIDPair>
            {
                new NetworkIDPair { ID = 10, gameObject = vehicle, SerializedTypeNames = new List<string> { typeof(UdonBehaviour).FullName } },
                new NetworkIDPair { ID = 11, gameObject = seat, SerializedTypeNames = NetworkIDAssignment.GetSerializedTypes(seat) },
                new NetworkIDPair { ID = 12, gameObject = boarding, SerializedTypeNames = new List<string>() },
                new NetworkIDPair { ID = 13, gameObject = Root("Unmanaged"), SerializedTypeNames = new List<string> { "Other.Type" } }
            };
            Assert.That(NetworkIDAssignment.GetSerializedTypes(vehicle), Is.Not.EqualTo(new List<string> { typeof(UdonBehaviour).FullName }),
                "車両のルートの今の型が古い型と同じ（判定にならない）");
        }

        [Test]
        public void 車両の中を指す型の古いNetworkIDは一覧の更新で外し型の合うIDと型のないIDと車両の外のIDは残す()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            RecordOldNetworkIds(first.Instance);
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("Network ID 10")), Is.True, "型の古い ID を一覧の確かめで見つける");

            List<string> changes = YakimaTankSceneRegistry.Update(_scene);

            Assert.That(Descriptor.NetworkIDCollection.Select(pair => pair.ID), Is.EquivalentTo(new[] { 11, 12, 13 }));
            Assert.That(changes.Any(c => c.Contains("Network ID")), Is.True, string.Join(" / ", changes));
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
        }

        [Test]
        public void ルートのUdonが増える前の型を記録した車両のNetworkIDも一覧の更新で外す()
        {
            // 0.5.0 までにビルドしたシーンでは、ルートに生存の状態の Udon がなく、UdonBehaviour が 1 つ少ない型を記録している（仕様書 0.6.0 の 1.6）。
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            GameObject vehicle = first.Instance;
            List<string> current = NetworkIDAssignment.GetSerializedTypes(vehicle);
            var previous = new List<string>(current);
            Assert.That(previous.Remove(typeof(UdonBehaviour).FullName), Is.True, "今の型に UdonBehaviour がない（判定にならない）");
            Descriptor.NetworkIDCollection = new List<NetworkIDPair>
            {
                new NetworkIDPair { ID = 20, gameObject = vehicle, SerializedTypeNames = previous }
            };

            YakimaTankSceneRegistry.Update(_scene);

            Assert.That(Descriptor.NetworkIDCollection.Select(pair => pair.ID), Has.No.Member(20));
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
        }

        [Test]
        public void 配置しても型の古い車両のNetworkIDを外す()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            RecordOldNetworkIds(first.Instance);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.True, second.Error);
            Assert.That(Descriptor.NetworkIDCollection.Select(pair => pair.ID), Has.No.Member(10));
        }

        [Test]
        public void ビルドの前の確かめは型の古い車両のNetworkIDを外してビルドを止めない()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            RecordOldNetworkIds(first.Instance);

            Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.True);
            Assert.That(Descriptor.NetworkIDCollection.Select(pair => pair.ID), Is.EquivalentTo(new[] { 11, 12, 13 }));
        }

        [Test]
        public void 管理用のルートが2つあれば止める()
        {
            YakimaTankScenePlacement.Place(_settings, _scene);
            new GameObject(YakimaTankScenePlacement.RootName);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(VehicleCount(), Is.EqualTo(1));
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
            proxy.vehicle = vehicleRoot == null ? null : (YakimaTankVehicle)UdonSharpEditorUtility.GetProxyBehaviour(YakimaTankRuntimeValues.FindVehicle(vehicleRoot));
            UdonSharpEditorUtility.CopyProxyToUdon(proxy);
            return panel;
        }

        private static GameObject[] Children(Transform container)
        {
            return container.Cast<Transform>().Select(t => t.gameObject).ToArray();
        }

        [Test]
        public void 入れ物にその車両を指すパネルが1枚あると2回目の配置は止まらず車両1台とパネル1枚のまま()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = first.Instance.transform.parent;
            GameObject panel = AddPanel(container, first.Instance);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + string.Join(" / ", second.Conflicts));
            Assert.That(second.Instance, Is.SameAs(first.Instance));
            Assert.That(Children(container), Is.EquivalentTo(new[] { first.Instance, panel }));
        }

        [Test]
        public void パネルが車両より前の子でも車両を見分ける()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = first.Instance.transform.parent;
            GameObject panel = AddPanel(container, first.Instance);
            panel.transform.SetAsFirstSibling();

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + string.Join(" / ", second.Conflicts));
            Assert.That(second.Instance, Is.SameAs(first.Instance));
        }

        [Test]
        public void パネルが2枚あれば変えずに止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = first.Instance.transform.parent;
            AddPanel(container, first.Instance);
            AddPanel(container, first.Instance);
            GameObject[] before = Children(container);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("2 枚")), Is.True, string.Join(" / ", second.Conflicts));
            Assert.That(Children(container), Is.EqualTo(before));
        }

        [Test]
        public void 別の車両を指すパネルがあれば変えずに止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = first.Instance.transform.parent;
            var other = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), _scene);
            other.transform.position = new Vector3(20f, 0f, 20f);
            AddPanel(container, other);
            GameObject[] before = Children(container);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("車両を指していません")), Is.True, string.Join(" / ", second.Conflicts));
            Assert.That(Children(container), Is.EqualTo(before));
        }

        [Test]
        public void 車両の指定がないパネルがあれば変えずに止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = first.Instance.transform.parent;
            AddPanel(container, null);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("車両を指していません")), Is.True, string.Join(" / ", second.Conflicts));
        }

        [Test]
        public void 入れ物にパネルでも車両でもないものがあれば変えずに止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = first.Instance.transform.parent;
            new GameObject("Extra").transform.SetParent(container, false);
            GameObject[] before = Children(container);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("Extra")), Is.True, string.Join(" / ", second.Conflicts));
            Assert.That(Children(container), Is.EqualTo(before));
        }

        [Test]
        public void 配置とパネルを置く処理を2回してもパネルは1枚で同じ入れ物の車両を指す()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            PanelPlacementResult firstPanel = YakimaTankDebugPanelPlacement.EnsurePanel(first);
            Assert.That(firstPanel.Succeeded, Is.True, firstPanel.Error);
            Assert.That(firstPanel.Created, Is.True);

            PlacementResult second = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(second.Succeeded, Is.True, second.Error + " " + string.Join(" / ", second.Conflicts));
            PanelPlacementResult secondPanel = YakimaTankDebugPanelPlacement.EnsurePanel(second);

            Assert.That(secondPanel.Succeeded, Is.True, secondPanel.Error);
            Assert.That(secondPanel.Created, Is.False);
            Assert.That(secondPanel.Panel, Is.SameAs(firstPanel.Panel));
            Transform container = second.Instance.transform.parent;
            Assert.That(Children(container).Count(YakimaTankDebugPanelPlacement.IsPanel), Is.EqualTo(1));
            Assert.That(YakimaTankDebugPanelPlacement.PointsTo(secondPanel.Panel, second.Instance), Is.True);
            Assert.That(VehicleCount(), Is.EqualTo(1));
        }

        [Test]
        public void 生成Prefabがなければ置かない()
        {
            AssetDatabase.DeleteAsset(_settings.outputPrefabPath);
            PlacementResult result = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(_scene.GetRootGameObjects().Any(g => g.name == YakimaTankScenePlacement.RootName), Is.False);
        }

        // ---- 全車両リセットのパネル（#7 R5。SPEC §2 の RST-UI、R1 から繰り越したボタンの配置での検査） ----

        private List<YakimaTankResetController> Controllers()
        {
            return YakimaTankSceneRegistry.FindResetControllers(_scene);
        }

        /// <summary>
        /// 管理用のルートの下にパネルが 1 枚、受付が 1 個で、受付がシーンの一覧と表示の部品を指し、Udon にも一覧が入っている。
        /// 押す当たり判定はボタンの面の 1 つだけ。パネルは Spawn の横で、前を Spawn へ向けたまま。
        /// </summary>
        private void AssertResetPanel(int vehicles, Vector3 position, Quaternion rotation, string when)
        {
            List<Transform> panels = Root(YakimaTankScenePlacement.RootName).transform.Cast<Transform>()
                .Where(t => t.name == YakimaTankResetPanelPlacement.PanelName).ToList();
            Assert.That(panels, Has.Count.EqualTo(1), when + "：パネルの枚数");
            Assert.That(Vector3.Distance(panels[0].position, position), Is.LessThan(1e-4f), when + "：パネルの位置");
            Assert.That(Quaternion.Angle(panels[0].rotation, rotation), Is.LessThan(0.01f), when + "：パネルの向き");

            YakimaTankResetController controller = Controllers().Single();
            YakimaTankVehicleRegistry registry = YakimaTankSceneRegistry.FindRegistries(_scene).Single();
            Assert.That(controller.transform.IsChildOf(panels[0]), Is.True, when + "：受付がパネルの中にない");
            Assert.That(controller.transform.parent.name, Is.EqualTo(YakimaTankResetPanelPlacement.CommonName), when + "：受付が共通操作欄にない");
            Assert.That(controller.registry, Is.SameAs(registry), when + "：受付の一覧");
            Assert.That(registry.vehicles, Has.Length.EqualTo(vehicles), when + "：一覧の台数");
            Assert.That(registry.vehicles, Has.All.Not.Null, when + "：一覧の車両");
            // 文字の型（UI）は、このテストのアセンブリから参照しないので、シリアライズの値で見る。
            Object statusText = new SerializedObject(controller).FindProperty("statusText").objectReferenceValue;
            Assert.That(statusText, Is.Not.Null, when + "：状態の文字");
            Assert.That(((Component)statusText).transform.IsChildOf(panels[0]), Is.True, when + "：状態の文字がパネルの中にない");
            Assert.That(controller.readyFace, Is.Not.Null, when + "：押せるときの面");
            Assert.That(controller.busyFace, Is.Not.Null, when + "：押せないときの面");
            Assert.That(panels[0].Find(YakimaTankResetPanelPlacement.CommonName).GetComponentsInChildren<Collider>(true), Is.EqualTo(new[] { controller.GetComponent<BoxCollider>() }),
                when + "：共通操作欄の押す当たり判定がボタンの面だけでない");
            AssertBotRowColliders(panels[0], when);
            Assert.That(controller.GetComponent<BoxCollider>().size, Is.EqualTo(YakimaTankResetPanelPlacement.ButtonSize), when + "：押す範囲がボタンの面と違う");

            UdonBehaviour udon = UdonSharpEditorUtility.GetBackingUdonBehaviour(controller);
            Assert.That(udon.InteractionText, Is.EqualTo(YakimaTankResetPanelPlacement.InteractText), when + "：Interact の案内");
            Assert.That(udon.SyncMethod, Is.EqualTo(VRC.SDKBase.Networking.SyncType.Manual), when + "：受付の同期方式");
            Assert.That(udon.publicVariables.TryGetVariableValue(nameof(YakimaTankResetController.registry), out object udonRegistry), Is.True, when + "：Udon の一覧の参照");
            Assert.That(udonRegistry, Is.SameAs(UdonSharpEditorUtility.GetBackingUdonBehaviour(registry)), when + "：Udon の一覧の参照");
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, when + "：確かめ");
        }

        /// <summary>共通操作欄の外の当たり判定は、Bot のモードのボタンに 1 つずつだけ。Bot の行のないパネルでは 0。</summary>
        private void AssertBotRowColliders(Transform panel, string when)
        {
            Transform common = panel.Find(YakimaTankResetPanelPlacement.CommonName);
            Collider[] others = panel.GetComponentsInChildren<Collider>(true).Where(c => !c.transform.IsChildOf(common)).ToArray();
            Assert.That(others, Is.EquivalentTo(YakimaTankSceneRegistry.FindBotButtons(_scene).Select(b => (Collider)b.GetComponent<BoxCollider>())),
                when + "：共通操作欄の外の当たり判定が Bot のボタンだけでない");
        }

        [UnityTest]
        public IEnumerator 全車両リセットのパネルは違う登録順と姿勢の車両で置いても再生成2回と保存再読込で1枚のまま全部の参照が有効([Values(2, 6)] int count)
        {
            List<YakimaTankSetupSettingsV0_8> all = SettingsAtPoses(count);

            // 一覧の順（置いた順）を、設定と位置の順の逆にする。
            foreach (YakimaTankSetupSettingsV0_8 settings in Enumerable.Reverse(all))
            {
                PlacementResult placed = YakimaTankScenePlacement.Place(settings, _scene);
                Assert.That(placed.Succeeded, Is.True, placed.Error);
            }

            string[] paths = all.Select(AssetDatabase.GetAssetPath).ToArray();
            string firstListed = YakimaTankScenePlacement.ContainerName(all[count - 1].placementId);
            ResetPanelResult first = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(first.Succeeded, Is.True, first.Error);
            Assert.That(first.Created, Is.True);
            Assert.That(YakimaTankSceneRegistry.FindRegistries(_scene).Single().vehicles[0].transform.parent.name, Is.EqualTo(firstListed), "一覧の順が置いた順でない（判定にならない）");

            // Spawn の横（右へ）に置き、前（-Z の面）を Spawn へ向ける。車両は Spawn の前方。
            Vector3 position = _spawn.position + Vector3.right * YakimaTankResetPanelPlacement.SpawnSideOffset;
            Quaternion rotation = Quaternion.LookRotation(Vector3.right, Vector3.up);
            AssertResetPanel(count, position, rotation, "置いた直後");

            string scenePath = _workspace.Folder + "/ResetPanel.unity";
            Assert.That(EditorSceneManager.SaveScene(_scene, scenePath), Is.True);
            yield return Reopen(scenePath);
            AssertResetPanel(count, position, rotation, "保存と再読込の後");

            for (int round = 1; round <= 2; round++)
            {
                SetupResult generated = YakimaTankSetupService.Generate(AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(paths[0]));
                Assert.That(generated.Succeeded, Is.True, generated.Error);
                foreach (string path in paths)
                {
                    PlacementResult again = YakimaTankScenePlacement.Place(AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(path), _scene);
                    Assert.That(again.Succeeded, Is.True, $"再生成 {round} 回目の配置：{again.Error} {string.Join(" / ", again.Conflicts)}");
                }

                ResetPanelResult panel = YakimaTankResetPanelPlacement.Ensure(_scene);
                Assert.That(panel.Succeeded, Is.True, $"再生成 {round} 回目のパネル：{panel.Error}");
                Assert.That(panel.Created, Is.False, $"再生成 {round} 回目にパネルを置き直した");
                AssertResetPanel(count, position, rotation, $"再生成 {round} 回目の更新の後");
                Assert.That(EditorSceneManager.SaveScene(_scene), Is.True);
                yield return Reopen(scenePath);
                AssertResetPanel(count, position, rotation, $"再生成 {round} 回目の保存と再読込の後");
            }

            Assert.That(Root("Unmanaged").transform.position, Is.EqualTo(new Vector3(5f, 1f, 5f)), "管理の外のオブジェクト");
            Assert.That(GetBlueprintId(Root("VRCWorld")), Is.EqualTo(BlueprintId));
        }

        [Test]
        public void 全車両リセットのパネルを置くときに一覧と参照と開始姿勢の欠けを見つけて止め受付の一覧の参照だけは入れ直す()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            YakimaTankVehicleSync sync = SyncOf(first.Instance);
            YakimaTankVehicleRegistry registry = YakimaTankSceneRegistry.FindRegistries(_scene).Single();

            RevertSpawnPose(first.Instance);
            ResetPanelResult pose = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(pose.Succeeded, Is.False, "開始姿勢の欠けを通した");
            Assert.That(pose.Problems.Any(p => p.Contains("開始姿勢")), Is.True, string.Join(" / ", pose.Problems));
            YakimaTankSceneRegistry.Update(_scene);
            Assert.That(YakimaTankResetPanelPlacement.Ensure(_scene).Succeeded, Is.True, "直した後に通らない");

            registry.vehicles = new[] { sync, null };
            ResetPanelResult list = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(list.Succeeded, Is.False, "一覧の欠けを通した");
            Assert.That(list.Problems.Any(p => p.Contains("消えた車両")), Is.True, string.Join(" / ", list.Problems));
            YakimaTankSceneRegistry.Update(_scene);

            YakimaTankVehicle vehicle = sync.vehicle;
            sync.vehicle = null;
            ResetPanelResult reference = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(reference.Succeeded, Is.False, "車両の参照の欠けを通した");
            Assert.That(reference.Problems.Any(p => p.Contains("自分の車体")), Is.True, string.Join(" / ", reference.Problems));
            sync.vehicle = vehicle;

            YakimaTankResetController controller = Controllers().Single();
            GameObject face = controller.readyFace;
            controller.readyFace = null;
            ResetPanelResult display = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(display.Succeeded, Is.False, "受付の表示の欠けを通した");
            Assert.That(display.Problems.Any(p => p.Contains("表示")), Is.True, string.Join(" / ", display.Problems));
            controller.readyFace = face;

            // 一覧は作り直されることがあるので、受付の一覧の参照は入れ直す（管理する参照）。
            controller.registry = null;
            ResetPanelResult rewired = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(rewired.Succeeded, Is.True, rewired.Error);
            Assert.That(rewired.Created, Is.False);
            Assert.That(controller.registry, Is.SameAs(registry));
            Assert.That(rewired.Changes.Any(c => c.Contains("一覧")), Is.True);
            Assert.That(Controllers(), Has.Count.EqualTo(1), "欠けを見つけた後の置き直しでパネルが増えた");
        }

        [Test]
        public void 車両がなければ全車両リセットのパネルを置かず製品の配置だけならボタンなしで一覧の確かめも通る()
        {
            ResetPanelResult none = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(none.Succeeded, Is.False, "0 台でパネルを置いた");
            Assert.That(Controllers(), Is.Empty);

            YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(Controllers(), Is.Empty, "製品の配置で受付を置いた");
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, "ボタンのないシーンを確かめで止めた");
        }

        [Test]
        public void 受付が2つあるか車両が0台か押す当たり判定がなければ確かめとビルドの前の確かめが止める()
        {
            PlacementResult first = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(YakimaTankResetPanelPlacement.Ensure(_scene).Succeeded, Is.True);
            YakimaTankResetController controller = Controllers().Single();

            Object.DestroyImmediate(controller.GetComponent<BoxCollider>());
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("当たり判定")), Is.True, "押す当たり判定がない");
            LogAssert.Expect(LogType.Error, new Regex("全車両リセットの受付"));
            Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.False);
            controller.gameObject.AddComponent<BoxCollider>().size = YakimaTankResetPanelPlacement.ButtonSize;
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, "直した後（判定にならない）");

            Object.DestroyImmediate(first.Instance);
            YakimaTankSceneRegistry.Update(_scene);
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("0 台")), Is.True, "車両が 0 台");

            // 足した受付は消さずに残す（U# の遅れた処理が、すぐ消した部品に触れて例外のログを出す。TearDown が処理を待ってから片付ける）。
            UdonSharpUndo.AddComponent<YakimaTankResetController>(new GameObject("ExtraReset"));
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("2 個")), Is.True, "受付が 2 つ");
            ResetPanelResult outside = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(outside.Succeeded, Is.False, "パネルの外の受付を通した");
            Assert.That(outside.Error, Does.Contain("パネルの外"), outside.Error);
        }

        [Test]
        public void 単体配置は受付の表示の欠けが残れば置き直しでも新しい配置でも成功にしない()
        {
            Assert.That(YakimaTankScenePlacement.Place(_settings, _scene).Succeeded, Is.True);
            Assert.That(YakimaTankResetPanelPlacement.Ensure(_scene).Succeeded, Is.True);
            YakimaTankResetController controller = Controllers().Single();
            controller.readyFace = null;

            PlacementResult again = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(again.Succeeded, Is.False, "同じ配置 ID の置き直しで、受付の表示の欠けを通した");
            Assert.That(again.Error, Does.Contain("配置の後の確かめ").And.Contain("表示"), again.Error);

            PlacementResult added = YakimaTankScenePlacement.Place(SecondSettings(), _scene);
            Assert.That(added.Succeeded, Is.False, "新しい配置で、受付の表示の欠けを通した");
            Assert.That(added.Error, Does.Contain("配置の後の確かめ").And.Contain("表示"), added.Error);
        }

        [Test]
        public void シーンに置いた車両は生成元の設定にだけ対応する()
        {
            PlacementResult result = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(result.Succeeded, Is.True, result.Error);
            UdonBehaviour vehicle = YakimaTankRuntimeValues.FindVehicle(result.Instance);
            Assert.That(YakimaTankPlayTuning.TargetProblem(vehicle, _settings), Is.Null);
            var copy = Object.Instantiate(_settings);
            try
            {
                Assert.That(YakimaTankPlayTuning.TargetProblem(vehicle, copy), Is.Not.Null);
            }
            finally
            {
                Object.DestroyImmediate(copy);
            }
        }

        [Test]
        public void 単体配置は非表示の一覧や受付が残れば成功にしない()
        {
            Assert.That(YakimaTankScenePlacement.Place(_settings, _scene).Succeeded, Is.True);
            Assert.That(YakimaTankResetPanelPlacement.Ensure(_scene).Succeeded, Is.True);
            GameObject registry = YakimaTankSceneRegistry.FindRegistries(_scene).Single().gameObject;
            GameObject controller = Controllers().Single().gameObject;
            foreach (GameObject hidden in new[] { registry, controller })
            {
                hidden.SetActive(false);
                PlacementResult again = YakimaTankScenePlacement.Place(_settings, _scene);
                Assert.That(again.Succeeded, Is.False, hidden.name);
                Assert.That(again.Error, Does.Contain("非表示"));
                hidden.SetActive(true);
            }
        }

        [Test]
        public void 単体配置は一覧が2個残れば成功にしない()
        {
            Assert.That(YakimaTankScenePlacement.Place(_settings, _scene).Succeeded, Is.True);

            // 足した一覧は消さずに残す（U# の遅れた処理が、すぐ消した部品に触れて例外のログを出す。TearDown が処理を待ってから片付ける）。
            UdonSharpUndo.AddComponent<YakimaTankVehicleRegistry>(new GameObject("ExtraRegistry"));
            PlacementResult again = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(again.Succeeded, Is.False, "一覧が 2 個のまま通した");
            Assert.That(again.Error, Does.Contain("配置の後の確かめ").And.Contain("2 個"), again.Error);
        }

        [Test]
        public void 単体配置は受付の一覧の参照を入れ直してから確かめる()
        {
            Assert.That(YakimaTankScenePlacement.Place(_settings, _scene).Succeeded, Is.True);
            Assert.That(YakimaTankResetPanelPlacement.Ensure(_scene).Succeeded, Is.True);
            YakimaTankResetController controller = Controllers().Single();
            controller.registry = null;

            PlacementResult again = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(again.Succeeded, Is.True, again.Error);
            Assert.That(controller.registry, Is.SameAs(YakimaTankSceneRegistry.FindRegistries(_scene).Single()));
            Assert.That(again.Changes.Any(c => c.Contains("受付")), Is.True, string.Join(" / ", again.Changes));
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
        }
        // ---- 6 台配置（PlaceFieldVehicles。単一設定の入口は廃止し、厳しい事前チェックと試験観点を取り込んだ） ----

        private YakimaTankSetupSettingsV0_8 SecondSettings()
        {
            var second = _workspace.CreateSettings(_settings.modelPrefab, "Second");
            second.outputPrefabPath = _settings.outputPrefabPath;
            return second;
        }

        private Transform ManagedRoot()
        {
            return _scene.GetRootGameObjects().SingleOrDefault(g => g.name == YakimaTankScenePlacement.RootName)?.transform;
        }

        private Transform Holder(string placementId)
        {
            return ManagedRoot()?.Find(YakimaTankScenePlacement.ContainerName(placementId));
        }

        private string FleetSnapshot()
        {
            Transform managed = ManagedRoot();
            if (managed == null)
            {
                return "(管理用のルートなし)";
            }

            return string.Join("\n", managed.GetComponentsInChildren<Transform>(true).Select(t =>
                YakimaTankModelPaths.GetPath(t, null) + "|" + t.position.ToString("F4") + t.rotation.ToString("F4") +
                "|" + t.childCount + "|" + t.gameObject.activeSelf));
        }

        private static YakimaTankFieldLayout LayoutWithSlots(params YakimaTankFieldSlot[] slots)
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            layout.Slots.Clear();
            layout.Slots.AddRange(slots);
            return layout;
        }

        private PlacementResult PlaceFleet(YakimaTankSetupSettingsV0_8 second, YakimaTankFieldLayout layout = null)
        {
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True, "前提：フィールドがある");
            PlacementResult result = layout == null
                ? YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene)
                : YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene, layout);
            Assert.That(result.Succeeded, Is.True, result.Error + " " + string.Join(" / ", result.Conflicts));
            result.CommitFieldSettings();
            return result;
        }

        /// <summary>一覧の順が枠順で、各入れ物に自車を指すパネルが 1 枚あること。</summary>
        private void AssertFleetSlotOrder(YakimaTankFieldLayout layout)
        {
            Transform field = ManagedRoot().Find(YakimaTankFieldPlacement.FieldName);
            List<YakimaTankVehicleSync> listed = YakimaTankSceneRegistry.FindVehicles(_scene);
            Assert.That(listed, Has.Count.EqualTo(layout.Slots.Count), "一覧の台数");
            Assert.That(YakimaTankSceneRegistry.FindRegistries(_scene).Single().vehicles, Is.EqualTo(listed),
                "一覧の配列も枠順");
            for (int i = 0; i < layout.Slots.Count; i++)
            {
                YakimaTankFieldSlot slot = layout.Slots[i];
                Vector3 local = field.InverseTransformPoint(listed[i].transform.position);
                Assert.That(Vector2.Distance(new Vector2(local.x, local.z), slot.Position), Is.LessThan(0.001f),
                    $"一覧の {i} 番目が枠 {slot.Name} の車両でない");
                Transform holder = listed[i].transform;
                while (holder.parent != ManagedRoot())
                {
                    holder = holder.parent;
                }
                List<GameObject> panels = holder.Cast<Transform>().Select(t => t.gameObject)
                    .Where(g => YakimaTankDebugPanelPlacement.IsPanel(g)).ToList();
                Assert.That(panels, Has.Count.EqualTo(1), slot.Name + " のパネルは 1 枚");
                GameObject vehicleRoot = holder.Cast<Transform>().Select(t => t.gameObject)
                    .Single(g => !YakimaTankDebugPanelPlacement.IsPanel(g));
                Assert.That(YakimaTankDebugPanelPlacement.PointsTo(panels[0], vehicleRoot), Is.True,
                    slot.Name + " のパネルが自車を指す");
            }
        }

        [Test]
        public void 初回は2設定で両軍3台ずつを置きパネルと一覧を枠順にし二回目は変更なし()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);

            Assert.That(VehicleCount(), Is.EqualTo(6));
            Assert.That(_settings.placementId, Is.Not.Empty, "A 軍先頭車の配置 ID");
            Assert.That(second.placementId, Is.Not.Empty, "B 軍先頭車の配置 ID");
            Assert.That(Holder(_settings.placementId), Is.Not.Null, "A1 の入れ物");
            Assert.That(Holder(_settings.placementId + "_A2"), Is.Not.Null, "A2 の入れ物");
            Assert.That(Holder(second.placementId + "_B3"), Is.Not.Null, "B3 の入れ物");
            AssertFleetSlotOrder(YakimaTankFieldLayout.CreateDefault());
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);

            List<YakimaTankVehicleSync> before = YakimaTankSceneRegistry.FindVehicles(_scene);
            PlacementResult repeat = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);
            Assert.That(repeat.Succeeded, Is.True, repeat.Error + " " + string.Join(" / ", repeat.Conflicts));
            Assert.That(repeat.Changes, Is.Empty, "二回目は何も書き換えない");
            Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene), Is.EqualTo(before), "車両は同じ物");
        }

        [Test]
        public void 競合があれば欠けた枠も作らず何も変えずに止める()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);
            Object.DestroyImmediate(Holder(second.placementId + "_B3").gameObject);
            new GameObject("Extra").transform.SetParent(Holder(_settings.placementId), false);
            string before = FleetSnapshot();
            string firstId = _settings.placementId;
            string secondId = second.placementId;

            PlacementResult result = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("Extra")), Is.True, string.Join(" / ", result.Conflicts));
            Assert.That(Holder(secondId + "_B3"), Is.Null, "欠けた枠を作り直さない");
            Assert.That(FleetSnapshot(), Is.EqualTo(before), "部分適用しない");
            Assert.That(_settings.placementId, Is.EqualTo(firstId), "設定も変えない");
            Assert.That(second.placementId, Is.EqualTo(secondId), "設定も変えない");
        }

        [Test]
        public void 管理の外の車両があれば何も作らずに止める()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True, "前提：フィールドがある");
            var unmanaged = (GameObject)PrefabUtility.InstantiatePrefab(
                AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), _scene);
            unmanaged.transform.position = new Vector3(20f, 1f, 20f);
            string before = FleetSnapshot();

            PlacementResult result = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("管理の外")), Is.True, string.Join(" / ", result.Conflicts));
            Assert.That(VehicleCount(), Is.EqualTo(1), "車両を作らない");
            Assert.That(FleetSnapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 同期のない車両も管理外として止める()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);
            UdonSharpUndo.AddComponent<YakimaTankVehicle>(new GameObject("SyncLess"));
            string before = FleetSnapshot();

            PlacementResult result = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("同期の Udon がない")), Is.True,
                string.Join(" / ", result.Conflicts));
            Assert.That(FleetSnapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 枠の入れ物が重なっていれば何も変えずに止める()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);
            Transform duplicate = Object.Instantiate(Holder(_settings.placementId).gameObject, ManagedRoot()).transform;
            duplicate.name = Holder(_settings.placementId).name;
            string before = FleetSnapshot();

            PlacementResult result = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("重複")), Is.True, string.Join(" / ", result.Conflicts));
            Assert.That(FleetSnapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 対応枠のない入れ物があれば何も変えずに止める()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);
            var extra = new GameObject(YakimaTankScenePlacement.ContainerName("legacy")).transform;
            extra.SetParent(ManagedRoot(), false);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(
                AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), _scene);
            instance.transform.SetParent(extra, false);
            string before = FleetSnapshot();

            PlacementResult result = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("対応する開始枠がありません")), Is.True,
                string.Join(" / ", result.Conflicts));
            Assert.That(FleetSnapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 枠の中が別のPrefabなら何も変えずに止める()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);
            Transform holder = Holder(_settings.placementId + "_A2");
            GameObject vehicle = holder.Cast<Transform>().Select(t => t.gameObject)
                .Single(g => !YakimaTankDebugPanelPlacement.IsPanel(g));
            Object.DestroyImmediate(vehicle);
            var other = (GameObject)PrefabUtility.InstantiatePrefab(_settings.modelPrefab, _scene);
            other.transform.SetParent(holder, false);
            string before = FleetSnapshot();

            PlacementResult result = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("インスタンス")), Is.True,
                string.Join(" / ", result.Conflicts));
            Assert.That(FleetSnapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 非表示の入れ物やパネルがあれば何も変えずに止める()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);
            Transform holder = Holder(_settings.placementId + "_A2");
            holder.gameObject.SetActive(false);
            string before = FleetSnapshot();

            PlacementResult hidden = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);
            Assert.That(hidden.Succeeded, Is.False);
            Assert.That(hidden.Conflicts.Any(c => c.Contains("非表示")), Is.True, string.Join(" / ", hidden.Conflicts));
            Assert.That(FleetSnapshot(), Is.EqualTo(before), "部分適用しない");

            holder.gameObject.SetActive(true);
            GameObject panel = Holder(second.placementId).Cast<Transform>().Select(t => t.gameObject)
                .Single(g => YakimaTankDebugPanelPlacement.IsPanel(g));
            panel.SetActive(false);
            before = FleetSnapshot();
            PlacementResult hiddenPanel = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);
            Assert.That(hiddenPanel.Succeeded, Is.False);
            Assert.That(hiddenPanel.Conflicts.Any(c => c.Contains("デバッグ UI が非表示")), Is.True,
                string.Join(" / ", hiddenPanel.Conflicts));
            Assert.That(FleetSnapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void パネルの大きさが手で変えられていれば何も変えずに止める()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);
            GameObject panel = Holder(_settings.placementId).Cast<Transform>().Select(t => t.gameObject)
                .Single(g => YakimaTankDebugPanelPlacement.IsPanel(g));
            panel.transform.localScale = panel.transform.localScale * 2f;
            string before = FleetSnapshot();

            PlacementResult result = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("デバッグ UI の大きさ")), Is.True,
                string.Join(" / ", result.Conflicts));
            Assert.That(FleetSnapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 一覧が2個あれば何も変えずに止める()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);
            UdonSharpUndo.AddComponent<YakimaTankVehicleRegistry>(new GameObject("ExtraRegistry"));
            string before = FleetSnapshot();

            PlacementResult result = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("一覧が 2 個以上")), Is.True,
                string.Join(" / ", result.Conflicts));
            Assert.That(FleetSnapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 枠が2台でも台数を固定せずに置ける()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            YakimaTankFieldLayout two = LayoutWithSlots(
                new YakimaTankFieldSlot { Name = "X1", Team = YakimaTankFieldTeam.A, Position = new Vector2(-10f, -48f), Yaw = 0f },
                new YakimaTankFieldSlot { Name = "Y1", Team = YakimaTankFieldTeam.B, Position = new Vector2(10f, 48f), Yaw = 180f });
            PlaceFleet(second, two);
            Assert.That(VehicleCount(), Is.EqualTo(2));
            AssertFleetSlotOrder(two);
        }

        [Test]
        public void 枠が7台でも台数を固定せずに置ける()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            YakimaTankFieldSlot[] slots = Enumerable.Range(0, 7).Select(i => new YakimaTankFieldSlot
            {
                Name = (i < 4 ? "A" : "B") + (i % 4 + 1),
                Team = i < 4 ? YakimaTankFieldTeam.A : YakimaTankFieldTeam.B,
                Position = new Vector2(-30f + i * 10f, i < 4 ? -48f : 48f),
                Yaw = i < 4 ? 0f : 180f
            }).ToArray();
            YakimaTankFieldLayout layout = LayoutWithSlots(slots);
            PlaceFleet(second, layout);
            Assert.That(VehicleCount(), Is.EqualTo(7));
            AssertFleetSlotOrder(layout);
        }

        [Test]
        public void 配置の枠を動かすと先頭車以外も追随する()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            YakimaTankFieldLayout before = LayoutWithSlots(
                new YakimaTankFieldSlot { Name = "X1", Team = YakimaTankFieldTeam.A, Position = new Vector2(-10f, -48f), Yaw = 0f },
                new YakimaTankFieldSlot { Name = "X2", Team = YakimaTankFieldTeam.A, Position = new Vector2(0f, -48f), Yaw = 0f },
                new YakimaTankFieldSlot { Name = "Y1", Team = YakimaTankFieldTeam.B, Position = new Vector2(10f, 48f), Yaw = 180f });
            PlaceFleet(second, before);
            Transform holder = Holder(_settings.placementId + "_X2");
            Vector3 position = holder.position;
            Vector3 leadPosition = Holder(_settings.placementId).position;

            YakimaTankFieldLayout after = LayoutWithSlots(
                new YakimaTankFieldSlot { Name = "X1", Team = YakimaTankFieldTeam.A, Position = new Vector2(-10f, -48f), Yaw = 0f },
                new YakimaTankFieldSlot { Name = "X2", Team = YakimaTankFieldTeam.A, Position = new Vector2(5f, -48f), Yaw = 0f },
                new YakimaTankFieldSlot { Name = "Y1", Team = YakimaTankFieldTeam.B, Position = new Vector2(10f, 48f), Yaw = 180f });
            PlacementResult result = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene, after);

            Assert.That(result.Succeeded, Is.True, result.Error + " " + string.Join(" / ", result.Conflicts));
            Assert.That(Vector3.Distance(holder.position, position), Is.EqualTo(5f).Within(0.001f),
                "枠の移動分だけ車両も動く");
            Assert.That(Holder(_settings.placementId).position, Is.EqualTo(leadPosition), "先頭車は動かない");
            AssertFleetSlotOrder(after);
        }

        [Test]
        public void 生成し直して再実行しても6台とパネルと一覧順が保たれる()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);
            List<YakimaTankVehicleSync> vehicles = YakimaTankSceneRegistry.FindVehicles(_scene);
            List<GameObject> panels = ManagedRoot().GetComponentsInChildren<Transform>(true)
                .Select(t => t.gameObject).Where(g => YakimaTankDebugPanelPlacement.IsPanel(g)).ToList();
            Assert.That(YakimaTankSetupService.Generate(_settings).Succeeded, Is.True, "前提：生成し直せる");

            PlacementResult result = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);

            Assert.That(result.Succeeded, Is.True, result.Error + " " + string.Join(" / ", result.Conflicts));
            Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene), Is.EqualTo(vehicles), "車両は同じ物");
            Assert.That(ManagedRoot().GetComponentsInChildren<Transform>(true)
                    .Select(t => t.gameObject).Where(g => YakimaTankDebugPanelPlacement.IsPanel(g)).ToList(),
                Is.EqualTo(panels), "パネルは同じ物");
            AssertFleetSlotOrder(YakimaTankFieldLayout.CreateDefault());
        }


        /// <summary>デバッグ UI の Prefab のインスタンスを入れ物に置く。vehicleRoot が null なら車両を指定しない。</summary>
        private static GameObject AddFleetPanel(Transform container, GameObject vehicleRoot)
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

        [Test]
        public void 別の車両を指すパネルがあれば何も変えずに止める()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);
            Transform holder = Holder(_settings.placementId + "_A2");
            GameObject panel = holder.Cast<Transform>().Select(t => t.gameObject)
                .Single(g => YakimaTankDebugPanelPlacement.IsPanel(g));
            Object.DestroyImmediate(panel);
            GameObject leadVehicle = Holder(_settings.placementId).Cast<Transform>().Select(t => t.gameObject)
                .Single(g => !YakimaTankDebugPanelPlacement.IsPanel(g));
            AddFleetPanel(holder, leadVehicle);
            string before = FleetSnapshot();

            PlacementResult result = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("車両を指していません")), Is.True,
                string.Join(" / ", result.Conflicts));
            Assert.That(FleetSnapshot(), Is.EqualTo(before), "部分適用しない");
        }

        [Test]
        public void 両軍で違う生成Prefabでも各軍の設定の車両を置く()
        {
            var second = _workspace.CreateSettings(_workspace.CreateModel("SecondTank"), "Second");
            // CreateSettings の生成先は既定で同じ OutputPath になるので、B 軍用に分ける。
            second.outputPrefabPath = _workspace.Folder + "/Generated/SecondVehicle.prefab";
            Assert.That(YakimaTankSetupService.Generate(second).Succeeded, Is.True, "前提：B 軍の生成");
            Assert.That(second.outputPrefabPath, Is.Not.EqualTo(_settings.outputPrefabPath), "前提：別の生成 Prefab");
            PlaceFleet(second);

            GameObject prefabA = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            GameObject prefabB = AssetDatabase.LoadAssetAtPath<GameObject>(second.outputPrefabPath);
            foreach (string id in new[] { _settings.placementId, _settings.placementId + "_A2", _settings.placementId + "_A3" })
            {
                GameObject vehicle = Holder(id).Cast<Transform>().Select(t => t.gameObject)
                    .Single(g => !YakimaTankDebugPanelPlacement.IsPanel(g));
                Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(vehicle), Is.SameAs(prefabA), id);
            }

            foreach (string id in new[] { second.placementId, second.placementId + "_B2", second.placementId + "_B3" })
            {
                GameObject vehicle = Holder(id).Cast<Transform>().Select(t => t.gameObject)
                    .Single(g => !YakimaTankDebugPanelPlacement.IsPanel(g));
                Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(vehicle), Is.SameAs(prefabB), id);
            }

            AssertFleetSlotOrder(YakimaTankFieldLayout.CreateDefault());
        }

        [Test]
        public void フィールドとリセットパネルを含む更新を2回しても2回目は変更なし()
        {
            YakimaTankSetupSettingsV0_8 second = SecondSettings();
            PlaceFleet(second);
            ResetPanelResult panel = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(panel.Succeeded, Is.True, panel.Error + " " + string.Join(" / ", panel.Problems));

            FieldPlacementResult field = YakimaTankFieldPlacement.Ensure(_scene);
            PlacementResult vehicles = YakimaTankScenePlacement.PlaceFieldVehicles(_settings, second, _scene);
            ResetPanelResult panelAgain = YakimaTankResetPanelPlacement.Ensure(_scene);

            Assert.That(field.Succeeded, Is.True, field.Error + " " + string.Join(" / ", field.Conflicts));
            Assert.That(vehicles.Succeeded, Is.True, vehicles.Error + " " + string.Join(" / ", vehicles.Conflicts));
            Assert.That(vehicles.Changes, Is.Empty, "二回目は何も書き換えない");
            Assert.That(panelAgain.Succeeded, Is.True, panelAgain.Error + " " + string.Join(" / ", panelAgain.Problems));
            Assert.That(panelAgain.Created, Is.False);
            AssertFleetSlotOrder(YakimaTankFieldLayout.CreateDefault());
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
        }

    }
}
