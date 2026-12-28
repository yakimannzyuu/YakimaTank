using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;
using State = Yakimannzyuu.YakimaTank.Editor.YakimaTankSpawnPoseState;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>手順 8 の、車両ごとの開始姿勢の表示・記録し直し・シーンの保存（SUP-OUT-01・SUP-MDL-01）。見た目と車両の重なりは人が確かめる。</summary>
    public sealed class YakimaTankSpawnPoseScreenTests
    {
        private TestWorkspace _workspace;
        private Settings _settings;
        private Settings _second;
        private Scene _scene;
        private string _scenePath;

        /// <summary>同じ生成 Prefab の 2 台を、違う位置と向きに置いて保存したシーン。</summary>
        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            GameObject model = _workspace.CreateModel();
            _settings = _workspace.CreateSettings(model);
            _second = _workspace.CreateSettings(model, "Second");
            SetPose(_settings, new Vector3(-6f, 0.4f, 5f), 25f);
            SetPose(_second, new Vector3(8f, 0.4f, 11f), 130f);
            SetupResult generated = YakimaTankSetupService.Generate(_settings);
            Assert.That(generated.Succeeded, Is.True, generated.Error);

            _scene = TestWorkspace.OpenEmptyScene();
            foreach (Settings settings in new[] { _settings, _second })
            {
                PlacementResult placed = YakimaTankScenePlacement.Place(settings, _scene);
                Assert.That(placed.Succeeded, Is.True, placed.Error);
            }

            _scenePath = _workspace.Folder + "/SpawnPose.unity";
            Assert.That(EditorSceneManager.SaveScene(_scene, _scenePath), Is.True);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            yield return TestWorkspace.WaitForDelayCalls();
            TestWorkspace.OpenEmptyScene();
            _workspace.Dispose();
        }

        [UnityTest]
        public IEnumerator 別モデルに替えた2台の片方だけの欠損とずれはビルドだけを止め更新と再検査と保存の後も各車の位置と向きが残る([Values] bool moved)
        {
            (Vector3 Position, Quaternion Rotation) first = PoseOf(Container(_settings));
            (Vector3 Position, Quaternion Rotation) second = PoseOf(Container(_second));
            string[] names = { Container(_settings).name, Container(_second).name };
            WithWindow(window =>
            {
                UseModel(_workspace.CreateModel("OtherTank"));
                window.Generate();
                Assert.That(window.Messages, Has.Some.StartsWith("車両：生成しました"), string.Join("\n", window.Messages));
                window.Place();
                Assert.That(window.Messages.Single(), Does.StartWith("配置："));
                AssertPoses(first, second);

                if (moved)
                {
                    second = (new Vector3(12f, 0.4f, -3f), Quaternion.Euler(0f, -40f, 0f));
                    Container(_second).SetPositionAndRotation(second.Position, second.Rotation);
                }
                else
                {
                    RevertSpawnPose(Vehicles()[1]);
                }

                Draw(window);
                Assert.That(window.ShownSpawnPoses.Select(status => status.State), Is.EqualTo(new[] { State.Recorded, moved ? State.Moved : State.Missing }));
                Assert.That(window.ShownSpawnPoses[1].Path, Does.Contain(names[1]), "どの車両かが分かる");
                LogAssert.Expect(LogType.Error, new Regex("ビルドを止めました"));
                Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.False, "ビルドの前の確かめ");
                Assert.That(window.CanGenerate, Is.True, "開始姿勢の問題では生成を止めない");
                window.Generate();
                Assert.That(window.Messages, Has.Some.StartsWith("車両：生成しました"), string.Join("\n", window.Messages));

                window.UpdateRegistry();
                Assert.That(window.Messages[0], Does.Contain(names[1]).And.Not.Contain(names[0]), "合っている車両は記録し直さない");
                Assert.That(window.Messages[1], Does.StartWith("再検査：").And.Contain("2 台").And.Contain("シーンを保存"));
                Draw(window);
                Assert.That(window.ShownSpawnPoses.Select(status => status.State), Is.All.EqualTo(State.Recorded));
                Assert.That(YakimaTankRegistryBuildCheck.Allows(_scene), Is.True, "更新の後の、ビルドの前の確かめ");

                window.SaveScene();
                Assert.That(window.Messages.Single(), Does.StartWith("シーンを保存しました"));
                Assert.That(_scene.isDirty, Is.False);
            });

            yield return TestWorkspace.WaitForDelayCalls();
            _scene = EditorSceneManager.OpenScene(_scenePath, OpenSceneMode.Single);
            AssertPoses(first, second);
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
        }

        [Test]
        public void 同期がほかの車両の車体を指す車両は更新しても直ったことにせず参照を直すと戻る()
        {
            List<YakimaTankVehicleSync> syncs = YakimaTankSceneRegistry.FindVehicles(_scene);
            YakimaTankVehicle own = syncs[0].vehicle;
            var before = (PoseOf(Container(_settings)), PoseOf(Container(_second)));
            WithWindow(window =>
            {
                syncs[0].vehicle = syncs[1].vehicle;
                Draw(window);
                Assert.That(window.ShownSpawnPoses.Select(status => status.State), Is.EqualTo(new[] { State.WrongBody, State.Recorded }));
                Assert.That(YakimaTankSetupWindow.MoveTarget(window.ShownSpawnPoses[0]), Is.SameAs(syncs[0].gameObject), "直す部品のある車両を選ぶ");

                window.UpdateRegistry();
                Assert.That(window.Messages[1], Does.StartWith("Error 再検査：").And.Contain("自分の車体").And.Contain(Container(_settings).name));

                syncs[0].vehicle = own;
                Assert.That(window.HasShownVehicleMoved(), Is.True, "参照を直したことに気づいて描き直す");
                Draw(window);
                Assert.That(window.ShownSpawnPoses.Select(status => status.State), Is.All.EqualTo(State.Recorded));
            });
            AssertPoses(before.Item1, before.Item2);
        }

        [Test]
        public void 描くだけでは記録もシーンの変更もせず車両を動かしたことに気づき動かすときに選ぶ物を示す()
        {
            var manual = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), _scene);
            manual.transform.position = new Vector3(20f, 0.4f, 0f);
            YakimaTankSceneRegistry.Update(_scene);
            Assert.That(EditorSceneManager.SaveScene(_scene), Is.True);
            WithWindow(window =>
            {
                Draw(window);
                Assert.That(window.HasShownVehicleMoved(), Is.False);
                Assert.That(window.ShownSpawnPoses.Select(YakimaTankSetupWindow.MoveTarget),
                    Is.EquivalentTo(new[] { Container(_settings).gameObject, Container(_second).gameObject, manual }));

                YakimaTankVehicle vehicle = manual.GetComponent<YakimaTankVehicle>();
                Vector3 recorded = vehicle.spawnPosition;
                manual.transform.position += Vector3.right;
                Assert.That(window.HasShownVehicleMoved(), Is.True);
                Draw(window);
                Assert.That(window.HasShownVehicleMoved(), Is.False, "描き直した後は、同じずれで描き直し続けない");
                YakimaTankSpawnPoseStatus shown = window.ShownSpawnPoses.Single(status => status.Sync.gameObject == manual);
                Assert.That(shown.State, Is.EqualTo(State.Moved));
                Assert.That(YakimaTankSetupWindow.SpawnPoseText(shown), Does.Contain("20.00").And.Contain("21.00"), "記録した位置と今の位置");
                Assert.That(vehicle.spawnPosition, Is.EqualTo(recorded));
                Assert.That(_scene.isDirty, Is.False);

                RevertSpawnPose(vehicle);
                Assert.That(window.HasShownVehicleMoved(), Is.True, "記録だけが消えたことにも気づく");
                Draw(window);
                Assert.That(window.HasShownVehicleMoved(), Is.False);

                Object.DestroyImmediate(manual);
                Assert.That(window.HasShownVehicleMoved(), Is.True, "消えた車両にも気づく");
            });
        }

        [Test]
        public void 動かした入れ物の位置を設定に入れると次の配置が競合せず未保存の変更は一緒に保存しない([Values] bool unsaved)
        {
            Transform container = Container(_settings);
            string id = _settings.placementId;
            string path = AssetDatabase.GetAssetPath(_settings);
            Vector3 before = _settings.placementPosition;
            var moved = new Vector3(-10f, 0.4f, -8f);
            if (unsaved)
            {
                _settings.mass += 1f;
                EditorUtility.SetDirty(_settings);
            }

            string file = TestWorkspace.Hash(path);
            WithWindow(window =>
            {
                Draw(window);
                Assert.That(window.ContainerMoved, Is.False);
                container.SetPositionAndRotation(moved, Quaternion.Euler(0f, 200f, 0f));
                window.UpdateRegistry();
                Draw(window);
                Assert.That(window.ContainerMoved, Is.True);
                Assert.That(YakimaTankScenePlacement.Place(_settings, _scene).Conflicts, Is.Not.Empty, "前提：記録し直しただけでは、配置が競合で止まる");
                Assert.That(_settings.placementPosition, Is.EqualTo(before), "押すまで設定を変えない");

                Undo.IncrementCurrentGroup();
                window.AdoptContainerPose();
                Assert.That(window.Messages.Single(), Does.StartWith("配置の位置：").And.Contain("-10.00"));
                Assert.That(window.Messages.Single().Contains("まだ保存していません"), Is.EqualTo(unsaved));
                Assert.That(TestWorkspace.Hash(path) == file, Is.EqualTo(unsaved), "ほかの未保存の変更があるときだけ、ファイルを書かない");
                Draw(window);
                Assert.That(window.ContainerMoved, Is.False);
            });

            PlacementResult placed = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(placed.Succeeded, Is.True, placed.Error + string.Join(" / ", placed.Conflicts));
            Assert.That(_settings.placementId, Is.EqualTo(id));
            AssertPoses((moved, Quaternion.Euler(0f, 200f, 0f)), PoseOf(Container(_second)));

            Undo.PerformUndo();
            Assert.That(_settings.placementPosition, Is.EqualTo(before), "Undo で設定の配置の位置が戻る");
        }

        private static void SetPose(Settings settings, Vector3 position, float yaw)
        {
            settings.hasPlacement = true;
            settings.placementPosition = position;
            settings.placementRotation = new Vector3(0f, yaw, 0f);
            TestWorkspace.Save(settings);
        }

        private void UseModel(GameObject model)
        {
            Settings mapped = _workspace.CreateSettings(model, "Mapped");
            _settings.modelPrefab = mapped.modelPrefab;
            _settings.body = mapped.body;
            _settings.leftWheels = mapped.leftWheels;
            _settings.rightWheels = mapped.rightWheels;
            _settings.turrets = mapped.turrets;
            EditorUtility.SetDirty(_settings);
        }

        private Transform Container(Settings settings)
        {
            return _scene.GetRootGameObjects().Single(root => root.name == YakimaTankScenePlacement.RootName).transform
                .Find(YakimaTankScenePlacement.ContainerName(settings.placementId));
        }

        private static (Vector3 Position, Quaternion Rotation) PoseOf(Transform transform)
        {
            return (transform.position, transform.rotation);
        }

        private YakimaTankVehicle[] Vehicles()
        {
            return YakimaTankSceneRegistry.FindVehicles(_scene).Select(sync => sync.vehicle).ToArray();
        }

        /// <summary>一覧の順の 2 台の、記録した開始姿勢と車体の位置と向き。</summary>
        private void AssertPoses(params (Vector3 Position, Quaternion Rotation)[] expected)
        {
            YakimaTankVehicle[] vehicles = Vehicles();
            Assert.That(vehicles.Length, Is.EqualTo(expected.Length));
            for (int index = 0; index < expected.Length; index++)
            {
                YakimaTankVehicle vehicle = vehicles[index];
                Assert.That(vehicle.hasSpawnPose, Is.True, $"{index} 台目の記録");
                Assert.That(Vector3.Distance(vehicle.spawnPosition, expected[index].Position), Is.LessThan(1e-3f), $"{index} 台目の開始の位置");
                Assert.That(Quaternion.Angle(vehicle.spawnRotation, expected[index].Rotation), Is.LessThan(0.05f), $"{index} 台目の開始の向き");
                Assert.That(Vector3.Distance(vehicle.body.transform.position, expected[index].Position), Is.LessThan(1e-3f), $"{index} 台目の車体の位置");
                Assert.That(Quaternion.Angle(vehicle.body.transform.rotation, expected[index].Rotation), Is.LessThan(0.05f), $"{index} 台目の車体の向き");
            }
        }

        /// <summary>開始姿勢を記録する前の版で置いた車両と同じ状態にする。</summary>
        private static void RevertSpawnPose(YakimaTankVehicle vehicle)
        {
            var serialized = new SerializedObject(vehicle);
            foreach (string name in new[] { nameof(YakimaTankVehicle.hasSpawnPose), nameof(YakimaTankVehicle.spawnPosition), nameof(YakimaTankVehicle.spawnRotation) })
            {
                PrefabUtility.RevertPropertyOverride(serialized.FindProperty(name), InteractionMode.AutomatedAction);
            }

            Assert.That(vehicle.hasSpawnPose, Is.False, "前提：開始姿勢の記録がない");
        }

        private static void Draw(YakimaTankSetupWindow window)
        {
            window.SendEvent(new Event { type = EventType.Layout });
            window.SendEvent(new Event { type = EventType.Repaint });
        }

        private void WithWindow(Action<YakimaTankSetupWindow> use)
        {
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                var serialized = new SerializedObject(window);
                serialized.FindProperty("settings").objectReferenceValue = _settings;
                serialized.FindProperty("step").intValue = (int)YakimaTankSetupStep.Output;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                window.ShowPopup();
                use(window);
            }
            finally
            {
                Object.DestroyImmediate(window);
            }
        }
    }
}
