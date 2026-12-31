using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;
using State = Yakimannzyuu.YakimaTank.Editor.YakimaTankBulkState;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>必須の部位と出力先の一括反映。対象の絞り込み、書かない条件、Undo を確かめる。</summary>
    public sealed class YakimaTankBulkPlanTests
    {
        private const string Body = nameof(Settings.body);
        private const string LeftWheels = nameof(Settings.leftWheels);
        private const string RightWheels = nameof(Settings.rightWheels);
        private const string Output = nameof(Settings.outputPrefabPath);

        private TestWorkspace _workspace;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
        }

        [TearDown]
        public void TearDown()
        {
            _workspace.Dispose();
        }

        [Test]
        public void 候補が揃うモデルでは反映1回で必須の欄だけが入りUndoとRedoでまとめて動く()
        {
            GameObject model = UniqueModel();
            Settings settings = EmptySettings(model);
            settings.mass = 1234f;
            string path = TestWorkspace.Save(settings);
            string file = TestWorkspace.Hash(path);
            string before = EditorJsonUtility.ToJson(settings);

            YakimaTankBulkPlan plan = Create(settings);

            Assert.That(plan.CanApply, Is.True, Describe(plan));
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before), "案を作るだけでは書かない");
            Assert.That(EditorUtility.IsDirty(settings), Is.False);

            Assert.That(YakimaTankBulkPlan.Apply(plan), Is.Null);

            Assert.That(settings.body, Is.SameAs(model.transform.Find("Hull")));
            Assert.That(settings.turrets, Has.Length.EqualTo(1));
            Assert.That(settings.turrets[0].turret, Is.SameAs(model.transform.Find(TestWorkspace.TurretPath)));
            Assert.That(settings.turrets[0].barrel, Is.SameAs(model.transform.Find(TestWorkspace.BarrelPath)));
            Assert.That(settings.turrets[0].muzzle == null, Is.True);
            Assert.That(settings.leftWheels.Select(wheel => wheel.name), Is.EqualTo(new[] { "Wheel3", "Wheel2", "Wheel1" }), "前から順");
            Assert.That(settings.leftWheels.All(wheel => wheel.parent.name == "Left"), Is.True);
            Assert.That(settings.rightWheels.All(wheel => wheel.parent.name == "Right"), Is.True);
            Assert.That(settings.rightWheels, Has.Length.EqualTo(3));
            Assert.That(settings.outputPrefabPath, Is.EqualTo(_workspace.OutputPath));
            Assert.That(settings.mass, Is.EqualTo(1234f));
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(file), "ファイルには保存しない");
            Assert.That(AssetDatabase.LoadMainAssetAtPath(_workspace.OutputPath) == null, Is.True, "生成しない");
            string after = EditorJsonUtility.ToJson(settings);

            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
            Assert.That(settings.modelPrefab, Is.SameAs(model));

            Undo.PerformRedo();
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(after));
        }

        [Test]
        public void もう入っている欄と手入力の出力先は対象にせず空の欄だけを入れる()
        {
            GameObject model = UniqueModel();
            Settings settings = EmptySettings(model);
            Transform[] left = { model.transform.Find("Left/Wheel1"), model.transform.Find("Left/Wheel3") };
            settings.leftWheels = left;
            settings.outputPrefabPath = _workspace.Folder + "/Mine.prefab";

            YakimaTankBulkPlan plan = YakimaTankBulkPlan.Create(settings);

            Assert.That(plan.Find(LeftWheels).State, Is.EqualTo(State.Keep));
            Assert.That(plan.Find(Output).State, Is.EqualTo(State.Keep));
            Assert.That(plan.Unused.Select(unused => unused.Info.Path), Is.EqualTo(new[] { "Left/Wheel2" }));
            Assert.That(YakimaTankBulkPlan.Apply(plan), Is.Null, Describe(plan));
            Assert.That(settings.leftWheels, Is.EqualTo(left));
            Assert.That(settings.outputPrefabPath, Is.EqualTo(_workspace.Folder + "/Mine.prefab"));
            Assert.That(settings.rightWheels, Has.Length.EqualTo(3));
            Assert.That(YakimaTankBulkPlan.HasEmptyField(settings), Is.False);
        }

        [Test]
        public void 埋まった設定には反映するものがなく何も書かない()
        {
            Settings settings = _workspace.CreateSettings(_workspace.CreateModel());
            TestWorkspace.Save(settings);
            string before = EditorJsonUtility.ToJson(settings);

            YakimaTankBulkPlan plan = YakimaTankBulkPlan.Create(settings);

            Assert.That(YakimaTankBulkPlan.HasEmptyField(settings), Is.False);
            Assert.That(plan.Items.Select(item => item.State), Is.All.EqualTo(State.Keep));
            AssertNotWritten(settings, plan, before);
        }

        [Test]
        public void 同名の兄弟と親子の二重候補と名前と位置の矛盾は一括に入れず理由を出す()
        {
            Settings same = EmptySettings(_workspace.CreateModel(), "Same");
            AssertWheelsNeedChoice(same, "同じ名前の兄弟");

            Settings nested = EmptySettings(TestWorkspace.EditModel(UniqueModel("Nested"), root => root.Find("Left").name = "LeftWheels"), "Nested");
            AssertWheelsNeedChoice(nested, "親子の両方");

            // 前後が逆のモデルで、向きの補正を忘れたとき。
            Settings reversed = EmptySettings(UniqueModel("Reversed"), "Reversed");
            reversed.modelRotation = new Vector3(0f, 180f, 0f);
            AssertWheelsNeedChoice(reversed, "横位置は");
        }

        [Test]
        public void 前後の位置が同じ輪があれば並び順を決めずWheelsRootから拾えればその順にする()
        {
            Settings tied = EmptySettings(TestWorkspace.EditModel(UniqueModel("Tied"), root =>
                root.Find("Left/Wheel2").localPosition = root.Find("Left/Wheel1").localPosition + Vector3.up * 0.1f), "TiedSettings");
            Assert.That(Create(tied).Find(LeftWheels).State, Is.EqualTo(State.Choose));
            StringAssert.Contains("並び順", Create(tied).Find(LeftWheels).Reason);

            GameObject model = TestWorkspace.EditModel(UniqueModel("Picked"), root =>
            {
                Transform wheels = new GameObject(YakimaTankWheelPicker.RootName).transform;
                wheels.SetParent(root, false);
                foreach (string side in new[] { "Left", "Right" })
                {
                    Transform suspension = root.Find(side);
                    suspension.name = side + "Suspension";
                    suspension.SetParent(wheels, false);
                }
            });

            YakimaTankBulkPlan plan = Create(EmptySettings(model, "PickedSettings"));

            Assert.That(plan.Find(LeftWheels).Parts.Select(wheel => wheel.name), Is.EqualTo(new[] { "Wheel1", "Wheel2", "Wheel3" }), Describe(plan));

            // 拾った輪の 1 つが除かれても、WheelsRoot の外の予備輪を転輪に混ぜない。
            TestWorkspace.EditModel(model, root =>
            {
                Transform wheel = root.Find("WheelsRoot/LeftSuspension/Wheel2");
                Object.Instantiate(wheel, root).name = "SpareWheel";
                Object.Instantiate(wheel, wheel).name = "WheelTire";
                root.Find("SpareWheel").position = wheel.position + Vector3.up;
            });
            plan = Create(AssetDatabase.LoadAssetAtPath<Settings>(_workspace.Folder + "/PickedSettings.asset"));
            Assert.That(plan.Find(LeftWheels).State, Is.EqualTo(State.Choose), Describe(plan));
            Assert.That(plan.Unused.Select(unused => unused.Info.Path), Does.Contain("SpareWheel"));
            Assert.That(plan.Find(RightWheels).State, Is.EqualTo(State.Assign), Describe(plan));
        }

        [Test]
        public void メッシュのない転輪のボーンを左右の親ではなく1つずつ入れ入れた後は候補に残さない()
        {
            Settings settings = EmptySettings(_workspace.CreateBoneWheelModel());

            // 半径はメッシュから求められないので、指定してある設定で確かめる。
            settings.wheelRadius = TestWorkspace.WheelRadius;

            YakimaTankBulkPlan plan = Create(settings);

            Assert.That(plan.CanApply, Is.True, Describe(plan));
            Assert.That(plan.Unused, Is.Empty, "末端のボーンと左右の親を、使わない輪として数えない");
            Assert.That(YakimaTankBulkPlan.Apply(plan), Is.Null);
            AssertBoneWheels(settings, LeftWheels, settings.leftWheels, TestWorkspace.LeftWheelsRootPath);
            AssertBoneWheels(settings, RightWheels, settings.rightWheels, TestWorkspace.RightWheelsRootPath);
            Assert.That(YakimaTankSetupValidator.HasErrors(YakimaTankSetupValidator.Validate(settings)), Is.False);
        }

        [Test]
        public void 半径のない設定の一括反映は半径の問題1件だけで止まり半径を入れれば反映できる()
        {
            Settings settings = EmptySettings(_workspace.CreateBoneWheelModel());

            YakimaTankBulkPlan plan = Create(settings);
            Assert.That(plan.CanApply, Is.False);
            Assert.That(plan.Problems, Has.Count.EqualTo(1), Describe(plan));
            Assert.That(plan.Problems[0], Does.Contain("転輪の半径").And.Contain("6 個"));

            settings.wheelRadius = TestWorkspace.WheelRadius;
            Assert.That(YakimaTankBulkPlan.Apply(Create(settings)), Is.Null);
            Assert.That(YakimaTankSetupValidator.Validate(settings), Is.Empty);
        }

        private static void AssertBoneWheels(Settings settings, string field, Transform[] wheels, string parent)
        {
            Transform root = settings.modelPrefab.transform;
            Assert.That(wheels, Is.EqualTo(new[] { "Wheel.001", "Wheel.002", "Wheel.003" }.Select(name => root.Find(parent + "/" + name)).ToArray()));
            var (rest, note) = new YakimaTankPartCandidates(settings.modelPrefab, Vector3.zero).ToAdd(field, settings);
            Assert.That(rest, Is.Empty);
            Assert.That(note, Is.Null);
        }

        [Test]
        public void 輪の親がもう入っていれば残りの輪を使わない理由に出す()
        {
            GameObject model = _workspace.CreateBoneWheelModel();
            Settings settings = EmptySettings(model);
            settings.leftWheels = new[] { model.transform.Find(TestWorkspace.LeftWheelsRootPath) };

            YakimaTankBulkPlan plan = Create(settings);

            Assert.That(plan.Find(LeftWheels).State, Is.EqualTo(State.Keep));
            Assert.That(plan.Unused.Select(unused => unused.Info.Path), Is.EqualTo(new[] { "Wheel.001", "Wheel.002", "Wheel.003" }
                .Select(name => TestWorkspace.LeftWheelsRootPath + "/" + name)), Describe(plan));
            Assert.That(plan.Unused.All(unused => unused.Reason.Contains("leftWheels[0]")), Is.True, Describe(plan));
        }

        [Test]
        public void 砲塔と砲身の組が1つに決まらなければ全体を反映しない()
        {
            Settings settings = EmptySettings(TestWorkspace.EditModel(UniqueModel(), root =>
            {
                Transform second = Object.Instantiate(root.Find(TestWorkspace.TurretPath), root.Find("Hull"));
                second.name = "SubTurret";
            }));
            TestWorkspace.Save(settings);
            string before = EditorJsonUtility.ToJson(settings);

            YakimaTankBulkPlan plan = Create(settings);

            Assert.That(plan.Find(YakimaTankSetupValidator.TurretField).State, Is.EqualTo(State.Choose));
            StringAssert.Contains("SubTurret", plan.Find(YakimaTankSetupValidator.TurretField).Reason);
            Assert.That(plan.Find(LeftWheels).State, Is.EqualTo(State.Assign));
            AssertNotWritten(settings, plan, before);
        }

        [Test]
        public void 名前で決まらない砲身は一括に入れず薦める部位を理由に出し選んだ後は反映できる()
        {
            GameObject model = TestWorkspace.EditModel(UniqueModel(), root => root.Find(TestWorkspace.BarrelPath).name = "Tube01");
            Settings settings = EmptySettings(model);
            TestWorkspace.Save(settings);

            YakimaTankBulkPlan plan = Create(settings);
            Assert.That(plan.Find(YakimaTankSetupValidator.TurretField).State, Is.EqualTo(State.Choose));
            Assert.That(plan.Find(YakimaTankSetupValidator.TurretField).Reason, Does.Contain(TestWorkspace.TurretPath));
            Assert.That(plan.Find(YakimaTankSetupValidator.BarrelField).Reason, Does.Contain("先に"));
            AssertNotWritten(settings, plan, EditorJsonUtility.ToJson(settings));

            Transform turret = model.transform.Find(TestWorkspace.TurretPath);
            Assert.That(YakimaTankPartFields.Assign(settings, YakimaTankSetupValidator.TurretField, turret), Is.Null);
            plan = Create(settings);
            Assert.That(plan.Find(YakimaTankSetupValidator.BarrelField).State, Is.EqualTo(State.Choose), "薦めるだけで、一括には入れない");
            Assert.That(plan.Find(YakimaTankSetupValidator.BarrelField).Reason, Does.Contain("Hull/Turret/Tube01"));
            Assert.That(plan.CanApply, Is.False);

            Assert.That(YakimaTankPartFields.Assign(settings, YakimaTankSetupValidator.BarrelField, turret.Find("Tube01")), Is.Null);
            Assert.That(YakimaTankBulkPlan.Apply(Create(settings)), Is.Null);
            Assert.That(YakimaTankSetupValidator.HasErrors(YakimaTankSetupValidator.Validate(settings)), Is.False);
        }

        [Test]
        public void 案を見せた後に設定かモデルか出力先が変われば何も書かない()
        {
            GameObject model = UniqueModel();
            Settings settings = EmptySettings(model);
            TestWorkspace.Save(settings);

            YakimaTankBulkPlan plan = Create(settings);
            settings.rightWheels = new[] { model.transform.Find("Right/Wheel1") };
            TestWorkspace.Save(settings);
            AssertNotWritten(settings, plan, EditorJsonUtility.ToJson(settings));

            plan = Create(settings);
            Assert.That(plan.CanApply, Is.True, Describe(plan));
            TestWorkspace.EditModel(model, root => root.Find("Left/Wheel1").localPosition += Vector3.forward * 5f);
            AssertNotWritten(settings, plan, EditorJsonUtility.ToJson(settings));

            // 履帯の Controller だけが先にある場合も、出力先がふさがっているとみなす。
            plan = Create(settings);
            Assert.That(plan.CanApply, Is.True, Describe(plan));
            AssetDatabase.CreateFolder(_workspace.Folder, "Generated");
            AssetDatabase.CreateAsset(new AnimationClip(), _workspace.Folder + "/Generated/Placeholder.anim");
            Assert.That(AssetDatabase.CopyAsset(_workspace.Folder + "/Generated/Placeholder.anim", YakimaTankTrackDisplay.ControllerPath(_workspace.OutputPath)), Is.True);
            AssertNotWritten(settings, plan, EditorJsonUtility.ToJson(settings));
        }

        [Test]
        public void 別の設定が使う出力先は空きとみなさず別のパスを示し選び直せば反映できる()
        {
            GameObject model = UniqueModel("Tank" + Guid.NewGuid().ToString("N"));
            Settings other = EmptySettings(model, "Other");
            other.outputPrefabPath = YakimaTankBulkPlan.DefaultOutput(model);
            Settings settings = EmptySettings(model);

            YakimaTankBulkPlan plan = YakimaTankBulkPlan.Create(settings);

            Assert.That(plan.Find(Output).State, Is.EqualTo(State.Choose));
            Assert.That(plan.CanApply, Is.False);
            Assert.That(plan.FreeOutput, Is.EqualTo($"Assets/YakimaTank Generated/{model.name} 2.prefab"));
            Assert.That(Draw(settings, settings).Occupancy, Is.Not.Null, "使用中の理由がある候補も描ける");
            Assert.That(YakimaTankBulkPlan.Apply(YakimaTankBulkPlan.Create(settings, plan.FreeOutput)), Is.Null);
            Assert.That(settings.outputPrefabPath, Is.EqualTo(plan.FreeOutput));
        }

        [Test]
        public void 出力先が使用中なら残っている物と使っている設定の両方を理由に出し持ち主の分からない物は消さない()
        {
            Settings other = EmptySettings(UniqueModel("OtherTank"), "Other");
            other.outputPrefabPath = _workspace.OutputPath;
            Settings settings = EmptySettings(UniqueModel());
            AssetDatabase.CreateFolder(_workspace.Folder, "Generated");
            string controller = YakimaTankTrackDisplay.ControllerPath(_workspace.OutputPath);
            UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(controller);
            YakimaTankOutputOccupancy.TrashForTests = AssetDatabase.DeleteAsset;
            try
            {
                YakimaTankBulkPlan plan = Create(settings);

                Assert.That(plan.Find(Output).State, Is.EqualTo(State.Choose));
                Assert.That(plan.Find(Output).Reason, Does.Contain(controller).And.Contain(AssetDatabase.GetAssetPath(other)));
                Assert.That(plan.Occupancy.CanReset, Is.False);
                Assert.That(YakimaTankOutputOccupancy.Reset(plan.Occupancy).Succeeded, Is.False);
                Assert.That(System.IO.File.Exists(controller), Is.True);
            }
            finally
            {
                YakimaTankOutputOccupancy.TrashForTests = null;
            }
        }

        [UnityTest]
        public IEnumerator 出力先が空の設定で前に自分が作った物はリセットすると同じ出力先を反映できる()
        {
            Settings settings = _workspace.CreateSettings(_workspace.CreateModel());
            Assert.That(YakimaTankSetupService.Generate(settings).Succeeded, Is.True);
            yield return TestWorkspace.WaitForDelayCalls();
            settings.outputPrefabPath = string.Empty;
            YakimaTankOutputOccupancy.TrashForTests = AssetDatabase.DeleteAsset;
            try
            {
                YakimaTankBulkPlan plan = Create(settings);
                Assert.That(plan.Find(Output).State, Is.EqualTo(State.Choose));
                Assert.That(plan.Occupancy.CanReset, Is.True, plan.Occupancy.Describe());

                YakimaTankOutputResetResult result = YakimaTankOutputOccupancy.Reset(plan.Occupancy);

                Assert.That(result.Succeeded, Is.True, result.Error);
                Assert.That(settings.outputPrefabPath, Is.Empty, "リセットは設定に書かない");
                Assert.That(Create(settings).Find(Output).State, Is.EqualTo(State.Assign));
            }
            finally
            {
                YakimaTankOutputOccupancy.TrashForTests = null;
            }
        }

        [TestCase("Packages/x/y.prefab")]
        [TestCase("Assets/NoExtension")]
        [TestCase("")]
        public void 使えない出力先では反映しない(string output)
        {
            Settings settings = EmptySettings(UniqueModel());
            TestWorkspace.Save(settings);

            AssertNotWritten(settings, YakimaTankBulkPlan.Create(settings, output), EditorJsonUtility.ToJson(settings));
        }

        [Test]
        public void 今のモデルにない参照が残っていれば一括では触らない()
        {
            Settings settings = EmptySettings(UniqueModel());
            settings.leftExtraWheels = new[] { _workspace.CreateModel("OtherTank").transform.Find("Hull") };
            TestWorkspace.Save(settings);

            YakimaTankBulkPlan plan = Create(settings);

            Assert.That(plan.Problems, Has.Count.EqualTo(1));
            AssertNotWritten(settings, plan, EditorJsonUtility.ToJson(settings));
        }

        [Test]
        public void 開いて描いただけでは書かず既存の設定では候補を開かない()
        {
            Settings settings = EmptySettings(UniqueModel());
            string path = TestWorkspace.Save(settings);
            string file = TestWorkspace.Hash(path);
            string before = EditorJsonUtility.ToJson(settings);

            Assert.That(Draw(settings, null), Is.Null);
            YakimaTankBulkPlan plan = Draw(settings, settings);

            Assert.That(plan, Is.Not.Null);
            Assert.That(plan.Find(Body).State, Is.EqualTo(State.Assign));
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
            Assert.That(EditorUtility.IsDirty(settings), Is.False);
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(file));
        }

        private YakimaTankBulkPlan Create(Settings settings)
        {
            return YakimaTankBulkPlan.Create(settings, _workspace.OutputPath);
        }

        /// <summary>輪の名前が Wheel1〜3（後ろから前）で、必須の候補が 1 つに決まるモデル。</summary>
        private GameObject UniqueModel(string name = "UniqueTank")
        {
            return TestWorkspace.EditModel(_workspace.CreateModel(name), root =>
            {
                foreach (string side in new[] { "Left", "Right" })
                {
                    Transform[] wheels = TestWorkspace.Children(root.Find(side));
                    for (int index = 0; index < wheels.Length; index++)
                    {
                        wheels[index].name = "Wheel" + (index + 1);
                    }
                }
            });
        }

        private Settings EmptySettings(GameObject model, string name = "Empty")
        {
            var settings = ScriptableObject.CreateInstance<Settings>();
            settings.modelPrefab = model;
            AssetDatabase.CreateAsset(settings, $"{_workspace.Folder}/{name}.asset");
            return settings;
        }

        private void AssertWheelsNeedChoice(Settings settings, string reason)
        {
            YakimaTankBulkPlan plan = Create(settings);
            Assert.That(plan.Find(LeftWheels).State, Is.EqualTo(State.Choose), Describe(plan));
            Assert.That(plan.Unused.Count(unused => unused.Reason.Contains(reason)), Is.GreaterThanOrEqualTo(3), Describe(plan));
            Assert.That(plan.CanApply, Is.False);
        }

        private static void AssertNotWritten(Settings settings, YakimaTankBulkPlan plan, string before)
        {
            Assert.That(YakimaTankBulkPlan.Apply(plan), Is.Not.Null, Describe(plan));
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
            Assert.That(EditorUtility.IsDirty(settings), Is.False);
        }

        private static string Describe(YakimaTankBulkPlan plan)
        {
            return string.Join("\n", plan.Items.Select(item => $"{item.State} {item.Field}: {item.Text} {item.Reason}")
                .Concat(plan.Problems).Concat(plan.Unused.Select(unused => $"{unused.Info.Path}: {unused.Reason}")));
        }

        private static YakimaTankBulkPlan Draw(Settings settings, Settings opened)
        {
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                var serialized = new SerializedObject(window);
                serialized.FindProperty("settings").objectReferenceValue = settings;
                serialized.FindProperty("bulkSettings").objectReferenceValue = opened;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                window.ShowPopup();
                window.position = new Rect(0f, 0f, 700f, 700f);
                window.SendEvent(new Event { type = EventType.Layout });
                window.SendEvent(new Event { type = EventType.Repaint });
                Assert.That(window.HasDrawnParts, Is.True, "描いていない（判定にならない）");
                return window.Bulk;
            }
            finally
            {
                window.Close();
            }
        }
    }
}
