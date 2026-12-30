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

        [UnityTest]
        public IEnumerator Prefabだけ消した後に残ったControllerを画面のリセットで消すと設定と材質を残して生成し直せる()
        {
            Generate();
            yield return TestWorkspace.WaitForDelayCalls();
            string output = _settings.outputPrefabPath;
            string controller = YakimaTankTrackDisplay.ControllerPath(output);
            Assert.That(AssetDatabase.DeleteAsset(output), Is.True);
            Assert.That(YakimaTankSetupValidator.HasErrors(YakimaTankSetupValidator.Validate(_settings)), Is.True, "前提：残った Controller で生成できない");
            string before = EditorJsonUtility.ToJson(_settings);
            string[] materials = YakimaTankSetupService.MaterialPaths(output).ToArray();
            Assert.That(materials.All(File.Exists), Is.True, "前提：共用の材質がある");
            YakimaTankOutputOccupancy.TrashForTests = AssetDatabase.DeleteAsset;

            WithWindow(window =>
            {
                Draw(window);
                Assert.That(window.Occupancy.Files.Select(file => file.Path), Is.EqualTo(new[] { controller }));
                Assert.That(window.Occupancy.Files[0].Owner, Is.EqualTo(AssetDatabase.GetAssetPath(_settings)));
                Assert.That(window.Occupancy.CanReset, Is.True, window.Occupancy.Describe());
                Assert.That(window.Occupancy.Confirmation(), Does.Contain(controller).And.Contain(AssetDatabase.GetAssetPath(_settings)));

                window.ResetOutput(window.Occupancy);

                Assert.That(window.Messages, Has.None.StartsWith("Error"), string.Join("\n", window.Messages));
                Assert.That(window.Messages, Has.Some.Contains(controller));
                Draw(window);
                Assert.That(window.Occupancy.IsFree, Is.True, window.Occupancy.Describe());
                Assert.That(window.CanGenerate, Is.True);
            });

            Assert.That(File.Exists(controller), Is.False);
            Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(before), "設定の値は変えない");
            Assert.That(materials.All(File.Exists), Is.True, "共用の材質は残す");
            Assert.That(_model != null, Is.True);
            Generate();
        }

        [UnityTest]
        public IEnumerator ラベルがなくても生成記録と一致すれば持ち主が分かり記録もなければ消さない([Values] bool recorded)
        {
            Generate();
            yield return TestWorkspace.WaitForDelayCalls();
            string output = _settings.outputPrefabPath;
            AssetDatabase.SetLabels(AssetDatabase.LoadMainAssetAtPath(output), new string[0]);
            if (!recorded)
            {
                File.Delete(YakimaTankOutputRecord.PathFor(YakimaTankGenerationPlan.SettingsGuid(_settings)));
            }

            YakimaTankOutputOccupancy.TrashForTests = AssetDatabase.DeleteAsset;
            YakimaTankOutputOccupancy shown = YakimaTankOutputOccupancy.Evaluate(_settings, output);
            YakimaTankOutputResetResult result = YakimaTankOutputOccupancy.Reset(shown);

            Assert.That(shown.Files.Count, Is.EqualTo(2));
            Assert.That(shown.CanReset, Is.EqualTo(recorded), shown.Describe());
            Assert.That(result.Succeeded, Is.EqualTo(recorded), result.Error);
            Assert.That(File.Exists(output), Is.EqualTo(!recorded));
            Assert.That(File.Exists(YakimaTankTrackDisplay.ControllerPath(output)), Is.EqualTo(!recorded));
        }

        [UnityTest]
        public IEnumerator リセットの一部が失敗したら理由と残りを示して成功と言わずもう一度押せば終わる([Values] bool throws)
        {
            Generate();
            yield return TestWorkspace.WaitForDelayCalls();
            string output = _settings.outputPrefabPath;
            string controller = YakimaTankTrackDisplay.ControllerPath(output);
            YakimaTankOutputOccupancy.TrashForTests = path =>
                path != output ? AssetDatabase.DeleteAsset(path) : throws ? throw new IOException("テストの失敗") : false;

            WithWindow(window =>
            {
                Draw(window);
                window.ResetOutput(window.Occupancy);

                string error = window.Messages.Single(message => message.StartsWith("Error リセット："));
                Assert.That(error, Does.Contain(output).And.Contain("もう一度"));
                Assert.That(!throws || error.Contains("テストの失敗"), Is.True, error);
                Assert.That(window.Messages, Has.None.Contains("空きました"));
                Assert.That(window.Messages, Has.Some.StartsWith("ごみ箱へ移しました").And.Some.Contains(controller));
                Assert.That(File.Exists(output), Is.True);

                YakimaTankOutputOccupancy.TrashForTests = AssetDatabase.DeleteAsset;
                Draw(window);
                Assert.That(window.Occupancy.CanReset, Is.True, window.Occupancy.Describe());
                window.ResetOutput(window.Occupancy);
                Assert.That(window.Messages, Has.Some.Contains("空きました"));
            });

            Assert.That(File.Exists(output), Is.False);
        }

        [UnityTest]
        public IEnumerator 消えたと報告されてもファイルが残っていればリセットを失敗にして続きを消さない()
        {
            Generate();
            yield return TestWorkspace.WaitForDelayCalls();
            var called = new System.Collections.Generic.List<string>();
            YakimaTankOutputOccupancy.TrashForTests = path =>
            {
                called.Add(path);
                return true;
            };

            YakimaTankOutputResetResult result = YakimaTankOutputOccupancy.Reset(YakimaTankOutputOccupancy.Evaluate(_settings, _settings.outputPrefabPath));

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Removed, Is.Empty);
            Assert.That(called, Is.EqualTo(new[] { YakimaTankTrackDisplay.ControllerPath(_settings.outputPrefabPath) }), "Controller に失敗したら Prefab に触らない");
            Assert.That(result.Remaining, Is.EqualTo(new[] { _settings.outputPrefabPath, YakimaTankTrackDisplay.ControllerPath(_settings.outputPrefabPath) }));
        }

        [UnityTest]
        public IEnumerator 画面を描いた後に配置してもリセットの確認には今の配置が出て消せなくなれば確認に進まない()
        {
            Generate();
            yield return TestWorkspace.WaitForDelayCalls();
            WithWindow(window =>
            {
                Draw(window);
                Assert.That(window.Occupancy.Placements, Is.Empty);
                YakimaTankScenePlacement.Place(_settings, _scene);

                YakimaTankOutputOccupancy current = window.RefreshForReset(window.Occupancy);

                Assert.That(current.Placements.Count, Is.EqualTo(1));
                Assert.That(current.Confirmation(), Does.Contain(current.Placements[0]));

                AssetDatabase.SetLabels(AssetDatabase.LoadMainAssetAtPath(_settings.outputPrefabPath), new string[0]);
                File.Delete(YakimaTankOutputRecord.PathFor(YakimaTankGenerationPlan.SettingsGuid(_settings)));
                Assert.That(window.RefreshForReset(window.Occupancy), Is.Null);
                Assert.That(window.Messages.Single(), Does.StartWith("Error リセット：").And.Contain("何も消していません"));
            });
        }

        [UnityTest]
        public IEnumerator 確認の後に対象かほかの設定の出力先が変わったら何も消さない([Values] bool file)
        {
            Generate();
            yield return TestWorkspace.WaitForDelayCalls();
            YakimaTankOutputOccupancy.TrashForTests = AssetDatabase.DeleteAsset;
            YakimaTankOutputOccupancy shown = YakimaTankOutputOccupancy.Evaluate(_settings, _settings.outputPrefabPath);
            Assert.That(shown.CanReset, Is.True, shown.Describe());

            if (file)
            {
                TestWorkspace.EditModel(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), root => new GameObject("Added").transform.SetParent(root, false));
            }
            else
            {
                _workspace.CreateSettings(_model, "Other");
            }

            YakimaTankOutputResetResult result = YakimaTankOutputOccupancy.Reset(shown);

            Assert.That(result.Error, Does.Contain("何も消していません"));
            Assert.That(result.Removed, Is.Empty);
            Assert.That(File.Exists(_settings.outputPrefabPath), Is.True);
            Assert.That(File.Exists(YakimaTankTrackDisplay.ControllerPath(_settings.outputPrefabPath)), Is.True);
        }

        [UnityTest]
        public IEnumerator リセットの確認に開いているシーンの配置を示し消しても別の設定が同じ出力先なら空いたと言わない()
        {
            Generate();
            YakimaTankScenePlacement.Place(_settings, _scene);
            yield return TestWorkspace.WaitForDelayCalls();
            Settings other = _workspace.CreateSettings(_model, "Other");
            YakimaTankOutputOccupancy.TrashForTests = AssetDatabase.DeleteAsset;
            YakimaTankOutputOccupancy shown = YakimaTankOutputOccupancy.Evaluate(_settings, _settings.outputPrefabPath);

            Assert.That(shown.Placements.Count, Is.EqualTo(1));
            Assert.That(shown.Confirmation(), Does.Contain(shown.Placements[0]).And.Contain(AssetDatabase.GetAssetPath(other)));

            // 配置の参照切れのログは人の確認で見る。ここでは車両を先に外す。
            TestWorkspace.OpenEmptyScene();
            YakimaTankOutputResetResult result = YakimaTankOutputOccupancy.Reset(YakimaTankOutputOccupancy.Evaluate(_settings, _settings.outputPrefabPath));

            Assert.That(result.Remaining, Is.Empty);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error, Does.Contain(AssetDatabase.GetAssetPath(other)));
        }

        private static void ClearHooks()
        {
            YakimaTankOutputOccupancy.TrashForTests = null;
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
