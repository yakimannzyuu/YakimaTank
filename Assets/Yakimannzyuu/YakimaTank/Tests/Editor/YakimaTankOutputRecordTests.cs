using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VRC.SDK3.Components;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;
using State = Yakimannzyuu.YakimaTank.Editor.YakimaTankOutputState;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>出力 Prefab の照合と、古い出力の配置の停止（SUP-OUT-01・SUP-UND-01）。見た目は人が確かめる。</summary>
    public sealed class YakimaTankOutputRecordTests
    {
        private TestWorkspace _workspace;
        private GameObject _model;
        private Settings _settings;
        private Scene _scene;

        [SetUp]
        public void SetUp()
        {
            ClearHooks();
            _workspace = new TestWorkspace();
            _model = _workspace.CreateModel();
            _settings = _workspace.CreateSettings(_model);
            _scene = TestWorkspace.OpenEmptyScene();
            GameObject floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(60f, 1f, 60f);
            var world = new GameObject("VRCWorld");
            world.transform.position = new Vector3(0f, 0f, -10f);
            world.AddComponent<VRCSceneDescriptor>().spawns = new[] { world.transform };
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            ClearHooks();
            yield return TestWorkspace.WaitForDelayCalls();
            TestWorkspace.OpenEmptyScene();
            _workspace.Dispose();
        }

        [UnityTest]
        public IEnumerator 生成すると現設定で生成済みになり配置と二回の再生成の後も変わらず車両とGUIDと外部参照を保つ()
        {
            Assert.That(StateNow(), Is.EqualTo(State.NotGenerated));
            Generate();
            Assert.That(StateNow(), Is.EqualTo(State.Current));
            string guid = AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath);
            string id = null;
            Vector3 position = default;
            GameObject vehicle = null;
            var constraint = new GameObject("Outside").AddComponent<LookAtConstraint>();
            WithWindow(window =>
            {
                Draw(window);
                Assert.That(window.CanPlace, Is.True);
                window.Place();
                Assert.That(window.Messages.Single(), Does.StartWith("配置：シーン"));
                Assert.That(_settings.hasPlacement, Is.True, "前提：初回の配置が設定に書いた");
                Assert.That(StateNow(), Is.EqualTo(State.Current), "配置専用の値は照合に入れない");
                id = _settings.placementId;
                position = _settings.placementPosition;
                vehicle = Container().GetChild(0).gameObject;
                constraint.AddSource(new ConstraintSource { sourceTransform = vehicle.transform, weight = 1f });
                for (int count = 0; count < 2; count++)
                {
                    window.Generate();
                    Assert.That(window.Messages, Has.Some.StartsWith("車両：生成しました"), string.Join("\n", window.Messages));
                    Assert.That(window.Messages, Has.Some.StartsWith("配置：この操作では置いていません"));
                }

                window.Place();
                Assert.That(window.Messages.Single(), Does.StartWith("配置："));
            });

            // UdonSharp の遅れた処理が、生成した Prefab を書き直さないこと。
            yield return TestWorkspace.WaitForDelayCalls();
            Assert.That(StateNow(), Is.EqualTo(State.Current));
            Assert.That(AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath), Is.EqualTo(guid));
            Assert.That((_settings.placementId, _settings.placementPosition), Is.EqualTo((id, position)));
            Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene).Count, Is.EqualTo(1));
            Assert.That(constraint.GetSource(0).sourceTransform, Is.SameAs(vehicle.transform));
        }

        [Test]
        public void 同じ階層の別モデルに替えると生成し直すまで配置できず生成後は同じ配置に新しいモデルが出る()
        {
            Generate();
            YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = Container();
            GameObject vehicle = container.GetChild(0).gameObject;
            Vector3 position = container.position;
            string id = _settings.placementId;
            string output = TestWorkspace.Hash(_settings.outputPrefabPath);
            GameObject other = _workspace.CreateModel("OtherTank");
            WithWindow(window =>
            {
                UseModel(other);
                string settingsFile = TestWorkspace.Hash(TestWorkspace.Save(_settings));
                Draw(window);
                Assert.That(window.CanGenerate, Is.True, "前提：設定の Error はない");
                Assert.That(window.Output.State, Is.EqualTo(State.Outdated));
                Assert.That(window.Output.Changes, Does.Contain("modelPrefab"));
                Assert.That(window.CanPlace, Is.False);

                window.Place();
                Assert.That(window.Messages.Single(), Does.StartWith("Error 配置").And.Contain("変えていません"));
                Assert.That(TestWorkspace.Hash(AssetDatabase.GetAssetPath(_settings)), Is.EqualTo(settingsFile));
                Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(output));
                Assert.That(ModelOf(vehicle), Is.SameAs(_model), "前の配置は残る");

                window.Generate();
                Draw(window);
                Assert.That(window.CanPlace, Is.True);
                window.Place();
                Assert.That(window.Messages.Single(), Does.StartWith("配置："));
            });

            Assert.That(Container(), Is.SameAs(container));
            Assert.That(container.GetChild(0).gameObject, Is.SameAs(vehicle));
            Assert.That((_settings.placementId, container.position), Is.EqualTo((id, position)));
            Assert.That(ModelOf(vehicle), Is.SameAs(other));
            Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene).Count, Is.EqualTo(1));
        }

        [Test]
        public void 画面の外からの共通生成にも描き直しだけで気づき値を戻せば生成済みに戻る()
        {
            WithWindow(window =>
            {
                Draw(window);
                Assert.That(window.Output.State, Is.EqualTo(State.NotGenerated));
                Assert.That(window.CanPlace, Is.False);

                Generate();
                Draw(window);
                Assert.That(window.Output.State, Is.EqualTo(State.Current));

                float mass = _settings.mass;
                _settings.mass = mass + 1f;
                Draw(window);
                Assert.That(window.Output.Changes, Is.EqualTo(new[] { "mass" }));
                _settings.mass = mass;
                Draw(window);
                Assert.That(window.Output.State, Is.EqualTo(State.Current));
            });
        }

        [Test]
        public void 出力のPrefabかControllerだけが変わっても再生成が必要になる([Values] bool controller)
        {
            Generate();
            string path = _settings.outputPrefabPath;
            if (controller)
            {
                path = YakimaTankTrackDisplay.ControllerPath(path);
                var asset = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
                asset.AddParameter("Edited", AnimatorControllerParameterType.Bool);
                AssetDatabase.SaveAssetIfDirty(asset);
            }
            else
            {
                TestWorkspace.EditModel(AssetDatabase.LoadAssetAtPath<GameObject>(path), root => new GameObject("Added").transform.SetParent(root, false));
            }

            YakimaTankOutputStatus status = YakimaTankOutputRecord.Evaluate(_settings);

            Assert.That(status.State, Is.EqualTo(State.Outdated));
            Assert.That(status.Changes, Is.EqualTo(new[] { path }));
        }

        [Test]
        public void モデルの形を変えると再生成が必要になり材質だけなら変わらない()
        {
            var material = new Material(Shader.Find("Unlit/Color"));
            AssetDatabase.CreateAsset(material, _workspace.Folder + "/Paint.mat");
            TestWorkspace.EditModel(_model, root => root.Find("Hull").GetComponent<MeshRenderer>().sharedMaterial = material);
            Generate();

            material.color = Color.red;
            AssetDatabase.SaveAssetIfDirty(material);
            Assert.That(StateNow(), Is.EqualTo(State.Current));

            TestWorkspace.EditModel(_model, root => root.Find("Hull").localScale *= 1.1f);
            YakimaTankOutputStatus status = YakimaTankOutputRecord.Evaluate(_settings);
            Assert.That(status.State, Is.EqualTo(State.Outdated));
            Assert.That(status.Changes, Is.EqualTo(new[] { AssetDatabase.GetAssetPath(_model) }));
        }

        [TestCase("なし")]
        [TestCase("壊れた")]
        [TestCase("別の形")]
        public void 生成の記録を読めなければ照合未確認になり配置できず再生成で戻る(string kind)
        {
            Generate();
            string record = YakimaTankOutputRecord.PathFor(YakimaTankGenerationPlan.SettingsGuid(_settings));
            if (kind == "なし")
            {
                File.Delete(record);
            }
            else
            {
                File.WriteAllText(record, kind == "壊れた" ? "{" : "{\"format\":999,\"fields\":[],\"files\":[]}");
            }

            WithWindow(window =>
            {
                Draw(window);
                Assert.That(window.Diagnostics, Is.Empty, "診断が 0 件でも昇格しない");
                Assert.That(window.Output.State, Is.EqualTo(State.Unverified));
                Assert.That(window.CanPlace, Is.False);
                window.Place();
                Assert.That(window.Messages.Single(), Does.StartWith("Error 配置"));
                Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene), Is.Empty);
            });

            Generate();
            Assert.That(StateNow(), Is.EqualTo(State.Current));
        }

        [Test]
        public void ほかの設定が同じ出力先へ生成した後は現設定で生成済みにしない()
        {
            Generate();
            Settings other = _workspace.CreateSettings(_model, "Other");
            Assert.That(YakimaTankSetupService.Generate(other, YakimaTankSetupService.CreateOverwriteConfirmation(other)).Succeeded, Is.True);

            Assert.That(YakimaTankOutputRecord.Evaluate(other).State, Is.EqualTo(State.Current));
            Assert.That(StateNow(), Is.Not.EqualTo(State.Current));
        }

        [Test]
        public void 中身が同じでも出力の対応の記録がほかの設定のものなら照合未確認にする()
        {
            Generate();
            Settings other = _workspace.CreateSettings(_model, "Other");

            YakimaTankGenerationPlan.RecordAdoption(_settings.outputPrefabPath, other);

            Assert.That(StateNow(), Is.EqualTo(State.Unverified));
        }

        [Test]
        public void 出力先を変えて生成すると前の出力の車両を今の出力の配置済みとして示さない()
        {
            Generate();
            YakimaTankScenePlacement.Place(_settings, _scene);
            WithWindow(window =>
            {
                Draw(window);
                Assert.That(window.PlacementText(_scene), Does.EndWith("配置済み"));

                _settings.outputPrefabPath = _workspace.Folder + "/Moved.prefab";
                window.Generate();
                Draw(window);

                Assert.That(window.Output.State, Is.EqualTo(State.Current));
                Assert.That(window.Messages, Has.None.Contains("自動で入ります"));
                Assert.That(window.PlacementText(_scene), Does.Contain("今の出力 Prefab の車両はない"));
            });
        }

        [Test]
        public void 描いた後に素材だけが変わっても押した時点で気づいて配置しない()
        {
            Generate();
            WithWindow(window =>
            {
                Draw(window);
                Assert.That(window.CanPlace, Is.True);
                TestWorkspace.EditModel(_model, root => root.Find("Hull").localScale *= 1.1f);

                window.Place();

                Assert.That(window.Messages.Single(), Does.StartWith("Error 配置"));
                Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene), Is.Empty);
            });
        }

        [Test]
        public void 初回の配置が一覧の確かめで失敗しても設定に保存した位置を示す()
        {
            Generate();
            UdonSharpUndo.AddComponent<YakimaTankVehicleRegistry>(new GameObject("Registry"));
            UdonSharpUndo.AddComponent<YakimaTankVehicleRegistry>(new GameObject("ExtraRegistry"));
            WithWindow(window =>
            {
                window.Place();

                Assert.That(window.Messages[0], Does.StartWith("Error 配置"));
                Assert.That(_settings.hasPlacement, Is.True, "前提：失敗の前に設定へ保存した");
                Assert.That(window.Messages, Has.Some.StartsWith("失敗の前に済んだこと").And.Some.Contains("初回の位置を決めて設定に保存した"));
            });
        }

        [Test]
        public void 保存後に失敗すると前の出力と配置を保ち前の出力のまま残ったものを示して配置を止める()
        {
            Generate();
            YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = Container();
            string controller = YakimaTankTrackDisplay.ControllerPath(_settings.outputPrefabPath);
            string[] before = { TestWorkspace.Hash(_settings.outputPrefabPath), TestWorkspace.Hash(controller) };
            string guid = AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath);
            Vector3 position = container.position;
            _settings.mass += 1f;
            EditorUtility.SetDirty(_settings);
            YakimaTankSetupService.AfterSaveForTests = _ => throw new InvalidOperationException("テストの失敗");
            WithWindow(window =>
            {
                window.Generate();

                Assert.That(window.Messages, Has.Some.StartsWith("Error 生成：").And.Some.Contains("テストの失敗"));
                Assert.That(window.Messages.Single(message => message.StartsWith("前のまま残っている出力：")),
                    Does.Contain(_settings.outputPrefabPath).And.Contain(controller));
                Assert.That(window.Messages, Has.None.StartsWith("Error 前の状態に戻っていない"));
                Assert.That(window.Messages, Has.Some.StartsWith("設定の保存と"));
                Draw(window);
                Assert.That(window.Output.Changes, Is.EqualTo(new[] { "mass" }));
                Assert.That(window.CanPlace, Is.False);
            });

            Assert.That(new[] { TestWorkspace.Hash(_settings.outputPrefabPath), TestWorkspace.Hash(controller) }, Is.EqualTo(before));
            Assert.That(AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath), Is.EqualTo(guid));
            Assert.That(Container().position, Is.EqualTo(position));
            Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene).Count, Is.EqualTo(1));
        }

        [Test]
        public void 復元にも失敗した出力は前の状態に戻っていないものとして示し配置を止める()
        {
            Generate();
            _settings.mass += 1f;
            string output = _settings.outputPrefabPath;
            YakimaTankSetupService.AfterSaveForTests = _ => throw new InvalidOperationException("テストの失敗");
            YakimaTankSetupService.BeforeRestoreForTests = path =>
            {
                if (path == output)
                {
                    throw new InvalidOperationException("復元の失敗");
                }
            };
            WithWindow(window =>
            {
                window.Generate();

                Assert.That(window.Messages.Single(message => message.StartsWith("Error 前の状態に戻っていない出力：")), Does.EndWith(output));
                Assert.That(window.Messages.Single(message => message.StartsWith("前のまま残っている出力：")), Does.Not.Contain(output));

                // 設定を生成のときの値に戻しても、変わった出力だけで止まること。
                _settings.mass -= 1f;
                Draw(window);
                Assert.That(window.Output.Changes, Does.Contain(output).And.Not.Contain("mass"));
                Assert.That(window.CanPlace, Is.False);
            });
        }

        [Test]
        public void 設定にErrorがあれば生成済みの出力でも配置せず何も書かない()
        {
            Generate();
            string file = TestWorkspace.Hash(AssetDatabase.GetAssetPath(_settings));
            YakimaTankSetupValidator.LayerLookupForTests = name => -1;
            WithWindow(window =>
            {
                Draw(window);
                Assert.That(window.Output.State, Is.EqualTo(State.Current), "前提：出力は合っている");
                Assert.That(window.CanPlace, Is.False);

                window.Place();

                Assert.That(window.Messages.Single(), Does.StartWith("Error 配置：設定に Error があります"));
            });
            Assert.That(_settings.hasPlacement, Is.False);
            Assert.That(TestWorkspace.Hash(AssetDatabase.GetAssetPath(_settings)), Is.EqualTo(file));
            Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene), Is.Empty);
        }

        [Test]
        public void 描いた後に外から変わった設定でも古い出力を配置しない()
        {
            Generate();
            WithWindow(window =>
            {
                Draw(window);
                Assert.That(window.CanPlace, Is.True);
                _settings.mass += 1f;

                window.Place();

                Assert.That(window.Messages.Single(), Does.StartWith("Error 配置"));
                Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene), Is.Empty);
            });
        }

        [Test]
        public void 配置の競合はシーンと入れ物の名前を付けて示し台数と位置を変えない()
        {
            Generate();
            YakimaTankScenePlacement.Place(_settings, _scene);
            Transform container = Container();
            container.position += Vector3.right;
            Vector3 moved = container.position;
            WithWindow(window =>
            {
                window.Place();

                Assert.That(window.Messages[0], Does.StartWith("Error 配置：シーン「"));
                Assert.That(window.Messages[1], Does.StartWith("Error 競合：").And.Contain(container.name));
            });
            Assert.That(container.position, Is.EqualTo(moved));
            Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene).Count, Is.EqualTo(1));
        }

        private static void ClearHooks()
        {
            YakimaTankSetupService.AfterSaveForTests = null;
            YakimaTankSetupService.BeforeRestoreForTests = null;
            YakimaTankSetupValidator.LayerLookupForTests = null;
        }

        private void Generate()
        {
            SetupResult result = YakimaTankSetupService.Generate(_settings);
            Assert.That(result.Succeeded, Is.True, result.Error);
        }

        private State StateNow()
        {
            return YakimaTankOutputRecord.Evaluate(_settings).State;
        }

        private void UseModel(GameObject model)
        {
            Settings mapped = _workspace.CreateSettings(model, "Mapped");
            _settings.modelPrefab = mapped.modelPrefab;
            _settings.body = mapped.body;
            _settings.leftWheels = mapped.leftWheels;
            _settings.rightWheels = mapped.rightWheels;
            _settings.turrets = mapped.turrets;
        }

        private Transform Container()
        {
            return _scene.GetRootGameObjects().Single(root => root.name == YakimaTankScenePlacement.RootName).transform
                .Find(YakimaTankScenePlacement.ContainerName(_settings.placementId));
        }

        /// <summary>配置した車両の中の Model が、どのモデルのアセットから来ているか。</summary>
        private static Object ModelOf(GameObject vehicle)
        {
            GameObject model = vehicle.transform.Find(YakimaTankSetupService.ModelName).gameObject;
            return PrefabUtility.GetCorrespondingObjectFromOriginalSource(model);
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
