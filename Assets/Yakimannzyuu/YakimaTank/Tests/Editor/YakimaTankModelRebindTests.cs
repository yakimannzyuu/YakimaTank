using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;
using State = Yakimannzyuu.YakimaTank.Editor.YakimaTankRebindState;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>モデルの差し替えの計画・確定・取消（SUP-MDL-01・SUP-UND-01）。</summary>
    public sealed class YakimaTankModelRebindTests
    {
        private const string Body = nameof(Settings.body);

        private TestWorkspace _workspace;
        private GameObject _a;
        private GameObject _b;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _a = UniqueModel("ModelA");
            _b = UniqueModel("ModelB");
        }

        [TearDown]
        public void TearDown()
        {
            _workspace.Dispose();
        }

        [Test]
        public void 同じ階層の別モデルなら非表示の砲塔と装甲も含めて全部見つかり参照だけが替わってUndo1回で戻る()
        {
            Settings settings = FullSettings();
            SetModel(settings, _b);
            string before = EditorJsonUtility.ToJson(settings);

            YakimaTankModelRebind plan = YakimaTankModelRebind.Create(settings);

            Assert.That(plan.Items.Select(item => item.Field), Is.EquivalentTo(new[]
            {
                "body", "leftWheels[0]", "leftWheels[1]", "leftWheels[2]", "rightWheels[0]", "rightWheels[1]", "rightWheels[2]",
                "turrets[0].turret", "turrets[0].barrel", "turrets[0].muzzle", "turrets[1].turret", "turrets[1].barrel", "armorZones[0].part",
                "leftExtraWheels[0]", "leftExtraWheels[1]", "rightExtraWheels[0]", "leftTrackTarget", "rightTrackTarget"
            }));
            Assert.That(plan.Items.Select(item => item.OldModel), Is.All.EqualTo("ModelA"));
            Assert.That(plan.Items.Where(item => item.Field != "leftExtraWheels[0]" && item.Field != "leftExtraWheels[1]" && !item.Field.StartsWith("turrets"))
                .Select(item => item.State), Is.All.EqualTo(State.Match), Describe(plan));
            foreach (YakimaTankRebindItem item in plan.Items)
            {
                Assert.That(YakimaTankModelPaths.GetPath(item.Found, _b.transform), Is.EqualTo(item.OldPath), item.Field);
                Assert.That(item.NewCenter, Is.EqualTo(item.OldCenter), item.Field);
                item.Selected = true;
            }

            Assert.That(YakimaTankModelRebind.Apply(plan), Is.Null, Describe(plan));

            Assert.That(YakimaTankModelRebind.OldFields(settings), Is.Empty);
            Assert.That(settings.turrets[1].barrel, Is.SameAs(_b.transform.Find(TestWorkspace.BarrelPath)));
            Assert.That(settings.armorZones[0].part, Is.SameAs(_b.transform.Find("Hull")));
            Assert.That(settings.leftTrackTarget, Is.SameAs(_b.transform.Find(TestWorkspace.LeftTrackPath).GetComponent<SkinnedMeshRenderer>()));
            Assert.That(settings.leftWheels.Select(wheel => wheel.name), Is.EqualTo(new[] { "Wheel2", "Wheel1", "Wheel3" }), "手で決めた順のまま");
            Assert.That(WithOldReferences(settings, plan), Is.EqualTo(before), "数値・素材・装甲の値・出力先・配置は変わらない");
            string after = EditorJsonUtility.ToJson(settings);

            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
            Assert.That(settings.modelPrefab, Is.SameAs(_b), "モデルの選択は別の Undo");

            Undo.PerformRedo();
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(after));
        }

        [Test]
        public void 計画を作って選び直しただけでは設定に書かず選択なしの反映も書かない()
        {
            Settings settings = PlainSettings();
            settings.modelPrefab = _b;
            string path = TestWorkspace.Save(settings);
            string file = TestWorkspace.Hash(path);
            string before = EditorJsonUtility.ToJson(settings);

            YakimaTankModelRebind plan = YakimaTankModelRebind.Create(settings);
            AssertNotWritten(settings, plan);
            plan.SelectMatches();
            Assert.That(plan.Pick(Body, _b.transform.Find("Left")), Is.Null);

            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
            Assert.That(EditorUtility.IsDirty(settings), Is.False);
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(file));
        }

        [Test]
        public void 曖昧な1件を残して一致候補だけを確定でき残りは旧参照のまま生成を止める()
        {
            TestWorkspace.EditModel(_b, root => Object.Instantiate(root.Find("Right/Wheel3"), root.Find("Right")).name = "Wheel3");
            Settings settings = PlainSettings();
            Transform old = settings.rightWheels[2];
            SetModel(settings, _b);

            YakimaTankModelRebind plan = YakimaTankModelRebind.Create(settings);
            Assert.That(plan.Items.Where(item => item.State != State.Match).Select(item => item.Field), Is.EqualTo(new[] { "rightWheels[2]" }), Describe(plan));
            Assert.That(plan.Find("rightWheels[2]").State, Is.EqualTo(State.Missing));
            Assert.That(plan.Find("rightWheels[2]").Reason, Does.Contain("曖昧"));
            plan.SelectMatches();
            Assert.That(plan.SelectedCount, Is.EqualTo(plan.Items.Count - 1));
            Assert.That(YakimaTankModelRebind.Apply(plan), Is.Null);

            Assert.That(settings.rightWheels[2], Is.SameAs(old));
            Assert.That(YakimaTankModelRebind.GenerationProblem(settings), Is.Not.Null);

            YakimaTankModelRebind rest = YakimaTankModelRebind.Create(settings);
            Transform chosen = TestWorkspace.Children(_b.transform.Find("Right")).Last();
            Assert.That(rest.Items.Select(item => item.Field), Is.EqualTo(new[] { "rightWheels[2]" }));
            Assert.That(rest.Pick("rightWheels[2]", chosen), Is.Null);
            Assert.That(YakimaTankModelRebind.Apply(rest), Is.Null);
            Assert.That(settings.rightWheels[2], Is.SameAs(chosen));
            Assert.That(YakimaTankModelRebind.GenerationProblem(settings), Is.Null);

            Undo.PerformUndo();
            Assert.That(settings.rightWheels[2], Is.SameAs(old), "2 回目の確定だけが戻る");
            Assert.That(settings.body, Is.SameAs(_b.transform.Find("Hull")));
        }

        [Test]
        public void 名前が変わった真ん中の輪はその位置だけを置き換えほかの順番と反対側を保つ()
        {
            TestWorkspace.EditModel(_b, root => root.Find("Left/Wheel2").name = "Disk");
            Settings settings = PlainSettings();
            Transform[] left = settings.leftWheels.ToArray();
            Transform[] right = settings.rightWheels.ToArray();
            SetModel(settings, _b);
            YakimaTankModelRebind plan = YakimaTankModelRebind.Create(settings);
            Assert.That(plan.Find("leftWheels[1]").State, Is.EqualTo(State.Missing));
            Assert.That(plan.Find("leftWheels[1]").Found == null, Is.True);

            Transform disk = _b.transform.Find("Left/Disk");
            Assert.That(plan.Pick("leftWheels[1]", _a.transform.Find("Left/Wheel2")), Is.Not.Null, "今のモデルの外は選べない");
            Assert.That(plan.Pick("leftWheels[1]", disk), Is.Null);
            Assert.That(YakimaTankModelRebind.Apply(plan), Is.Null);

            Assert.That(settings.leftWheels, Is.EqualTo(new[] { left[0], disk, left[2] }));
            Assert.That(settings.rightWheels, Is.EqualTo(right));
        }

        [Test]
        public void 同名の兄弟と前後の入れ替わりと左右の入れ替わりは一致に含めず片方を直しても一致に変わらない()
        {
            GameObject numbered = _workspace.CreateModel("Numbered");
            Settings same = _workspace.CreateSettings(numbered, "Same");
            same.modelPrefab = TestWorkspace.EditModel(_workspace.CreateModel("NumberedB"), root => root.Find("Left").GetChild(0).SetAsLastSibling());
            YakimaTankModelRebind plan = YakimaTankModelRebind.Create(same);
            AssertReview(plan, "leftWheels[1]", "同じ名前の兄弟");
            Assert.That(plan.Find("leftWheels[1]").NewCenter, Is.Not.EqualTo(plan.Find("leftWheels[1]").OldCenter), "兄弟の順が替わり、同じ番号が別の輪を指す");
            Assert.That(plan.Find("leftWheels[1]").OldPath, Is.EqualTo("Left/Wheel[1]"));
            plan.SelectMatches();
            Assert.That(plan.Items.Where(item => item.Field.Contains("Wheels")).Any(item => item.Selected), Is.False);

            TestWorkspace.EditModel(_b, SwapLeftEnds);
            Settings swapped = PlainSettings("Swapped");
            SetModel(swapped, _b);
            plan = YakimaTankModelRebind.Create(swapped);
            AssertReview(plan, "leftWheels[0]", "前後の並び");
            Assert.That(plan.Find("rightWheels[0]").State, Is.EqualTo(State.Match), Describe(plan));
            Assert.That(plan.Find("leftWheels[0]").NewCenter, Is.Not.EqualTo(plan.Find("leftWheels[0]").OldCenter));
            plan.Find("leftWheels[0]").Selected = true;
            Assert.That(YakimaTankModelRebind.Apply(plan), Is.Null);
            AssertReview(YakimaTankModelRebind.Create(swapped), "leftWheels[2]", "前後の並び");

            GameObject mirrored = TestWorkspace.EditModel(UniqueModel("Mirrored"), root =>
            {
                root.Find("Left").name = "Swap";
                root.Find("Right").name = "Left";
                root.Find("Swap").name = "Right";
            });
            Settings sides = PlainSettings("Sides");
            SetModel(sides, mirrored);
            AssertReview(YakimaTankModelRebind.Create(sides), "leftWheels[0]", "左右が変わった");
        }

        [Test]
        public void 一部だけ確定して次のモデルに替えると行ごとに実際の元のモデルから照合する()
        {
            GameObject c = UniqueModel("ModelC");
            Settings settings = PlainSettings();
            SetModel(settings, _b);
            YakimaTankModelRebind plan = YakimaTankModelRebind.Create(settings);
            plan.Find(Body).Selected = true;
            Assert.That(YakimaTankModelRebind.Apply(plan), Is.Null);

            // B のアセットの名前を変えた車体は、B のパスで C を探すと見つからない。A のパスで代用しない。
            TestWorkspace.EditModel(_b, root => root.Find("Hull").name = "HullOfB");
            SetModel(settings, c);
            plan = YakimaTankModelRebind.Create(settings);

            Assert.That(plan.Find(Body).OldModel, Is.EqualTo("ModelB"));
            Assert.That(plan.Find(Body).OldPath, Is.EqualTo("HullOfB"));
            Assert.That(plan.Find(Body).State, Is.EqualTo(State.Missing));
            Assert.That(plan.Find("leftWheels[0]").OldModel, Is.EqualTo("ModelA"));
            Assert.That(plan.Find("leftWheels[0]").Found, Is.SameAs(c.transform.Find("Left/Wheel1")));

            SetModel(settings, _a);
            Assert.That(YakimaTankModelRebind.OldFields(settings), Is.EqualTo(new[] { Body }), "A に戻せば、A のままの参照は旧参照でなくなる");
        }

        [Test]
        public void 元のモデルが行ごとに違っても前後が入れ替わった輪と装甲は一致にしない()
        {
            GameObject c = TestWorkspace.EditModel(UniqueModel("ModelC"), SwapLeftEnds);
            Settings settings = PlainSettings();
            settings.armorZones = new[]
            {
                new YakimaTankArmorZone { part = settings.leftWheels[0] },
                new YakimaTankArmorZone { part = settings.leftWheels[2] }
            };
            SetModel(settings, _b);
            YakimaTankModelRebind plan = YakimaTankModelRebind.Create(settings);
            plan.Find("leftWheels[0]").Selected = true;
            plan.Find("armorZones[0].part").Selected = true;
            Assert.That(YakimaTankModelRebind.Apply(plan), Is.Null);

            SetModel(settings, c);
            plan = YakimaTankModelRebind.Create(settings);

            Assert.That(plan.Find("leftWheels[0]").OldModel, Is.EqualTo("ModelB"));
            Assert.That(plan.Find("leftWheels[2]").OldModel, Is.EqualTo("ModelA"));
            foreach (string field in new[] { "leftWheels[0]", "leftWheels[2]", "armorZones[0].part", "armorZones[1].part" })
            {
                AssertReview(plan, field, "前後の並び");
            }

            Assert.That(plan.Find("rightWheels[0]").State, Is.EqualTo(State.Match), Describe(plan));
        }

        [Test]
        public void 消えた参照はルートへの参照と区別し自動の候補を出さない()
        {
            TestWorkspace.EditModel(_a, root => new GameObject("Tip").transform.SetParent(root, false));
            Settings settings = PlainSettings();
            settings.body = _a.transform;
            settings.leftExtraWheels = new[] { _a.transform.Find("Tip") };
            TestWorkspace.Save(settings);
            TestWorkspace.EditModel(_a, root => Object.DestroyImmediate(root.Find("Tip").gameObject));
            SetModel(settings, _b);

            YakimaTankModelRebind plan = YakimaTankModelRebind.Create(settings);

            Assert.That(plan.Find(Body).OldPath, Is.Empty);
            Assert.That(plan.Find(Body).Found, Is.SameAs(_b.transform));
            YakimaTankRebindItem lost = plan.Find("leftExtraWheels[0]");
            Assert.That(lost, Is.Not.Null, "消えた参照が一覧にない");
            Assert.That(lost.OldPath, Is.Null);
            Assert.That(lost.Found == null, Is.True);
            Assert.That(lost.State, Is.EqualTo(State.Missing));
        }

        [Test]
        public void 輪の要素と任意の欄は明示すれば外せてUndoで戻り必須の欄はここでは外せない()
        {
            Settings settings = FullSettings();
            SetModel(settings, _b);
            string before = EditorJsonUtility.ToJson(settings);
            Transform[] left = settings.leftWheels.ToArray();

            Assert.That(YakimaTankModelRebind.Clear(YakimaTankModelRebind.Create(settings), "leftWheels[1]"), Is.Null);
            Assert.That(settings.leftWheels, Is.EqualTo(new[] { left[0], left[2] }));
            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));

            foreach (string field in new[] { "turrets[0].muzzle", "rightTrackTarget" })
            {
                Assert.That(YakimaTankModelRebind.Clear(YakimaTankModelRebind.Create(settings), field), Is.Null, field);
                Assert.That(YakimaTankPartFields.CurrentId(settings, field), Is.EqualTo(0), field);
                Undo.PerformUndo();
                Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before), field);
            }

            foreach (string field in new[] { Body, "turrets[0].turret", "turrets[1].barrel", "armorZones[0].part" })
            {
                Assert.That(YakimaTankModelRebind.Clear(YakimaTankModelRebind.Create(settings), field), Is.Not.Null, field);
            }

            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
        }

        [Test]
        public void 見せた後にモデルか参照か候補が変わるかUndoした計画では何も書かない()
        {
            // モデルの作成も Undo に積まれるので、設定の変更より先に作る。
            GameObject c = UniqueModel("ModelC");
            Settings settings = PlainSettings();
            SetModel(settings, _b);

            YakimaTankModelRebind plan = SelectedPlan(settings);
            SetModel(settings, c);
            AssertNotWritten(settings, plan);

            // モデルの変更を Undo で B に戻し、さらに A まで戻す。
            Undo.PerformUndo();
            Assert.That(settings.modelPrefab, Is.SameAs(_b));
            plan = SelectedPlan(settings);
            Undo.PerformUndo();
            Assert.That(settings.modelPrefab, Is.SameAs(_a), "判定の前提：A に戻っている");
            AssertNotWritten(settings, plan);
            SetModel(settings, _b);

            plan = SelectedPlan(settings);
            Array.Reverse(settings.leftWheels);
            AssertNotWritten(settings, plan);

            plan = SelectedPlan(settings);
            TestWorkspace.EditModel(_b, root => root.Find("Hull").localPosition += Vector3.up);
            AssertNotWritten(settings, plan);

            // どの行の候補でもない部位が消えても計画は同じなので、選んだ部位そのものを確かめて止める。
            plan = SelectedPlan(settings);
            Assert.That(plan.Pick(Body, _b.transform.Find("LeftExtra")), Is.Null);
            TestWorkspace.EditModel(_b, root => Object.DestroyImmediate(root.Find("LeftExtra").gameObject));
            Assert.That(plan.IsSameAs(YakimaTankModelRebind.Create(settings)), Is.True, "判定の前提：計画は変わらない");
            AssertNotWritten(settings, plan);

            plan = SelectedPlan(settings);
            Assert.That(plan.Pick(Body, _b.transform.Find("Left/Wheel1")), Is.Null);
            TestWorkspace.EditModel(_b, root => Object.DestroyImmediate(root.Find("Left/Wheel1").gameObject));
            AssertNotWritten(settings, plan);
        }

        [TestCase("leftExtraWheels")]
        [TestCase("rightTrackTarget")]
        [TestCase("armorZones")]
        public void 共通の検証が見ない任意の欄の旧参照も生成を止める理由になる(string field)
        {
            Settings settings = PlainSettings();
            Assert.That(YakimaTankModelRebind.GenerationProblem(settings), Is.Null);
            settings.leftExtraWheels = field == "leftExtraWheels" ? new[] { _b.transform.Find("LeftExtra") } : new Transform[0];
            settings.rightTrackTarget = field == "rightTrackTarget" ? _b.transform.Find(TestWorkspace.RightTrackPath).GetComponent<SkinnedMeshRenderer>() : null;
            settings.armorZones = field == "armorZones" ? new[] { new YakimaTankArmorZone { part = _b.transform.Find("Hull") } } : new YakimaTankArmorZone[0];

            Assert.That(YakimaTankModelRebind.OldFields(settings).Single(), Does.StartWith(field));
            Assert.That(YakimaTankModelRebind.GenerationProblem(settings), Is.Not.Null);
        }

        [Test]
        public void 画面は描いただけでは書かず数値の変更では選択を残しモデルが変われば選択を捨てる()
        {
            Settings settings = PlainSettings();
            settings.modelPrefab = _b;
            settings.outputPrefabPath = string.Empty;
            string path = TestWorkspace.Save(settings);
            string file = TestWorkspace.Hash(path);
            string before = EditorJsonUtility.ToJson(settings);
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                var serialized = new SerializedObject(window);
                serialized.FindProperty("settings").objectReferenceValue = settings;
                serialized.FindProperty("bulkSettings").objectReferenceValue = settings;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                window.ShowPopup();
                window.position = new Rect(0f, 0f, 479f, 700f);
                Draw(window);

                YakimaTankModelRebind plan = window.Rebind;
                Assert.That(plan, Is.Not.Null, "差し替えの項目を描いていない（判定にならない）");
                Assert.That(window.Bulk, Is.Null, "差し替えを先に確かめる");
                Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
                Assert.That(EditorUtility.IsDirty(settings), Is.False);
                Assert.That(TestWorkspace.Hash(path), Is.EqualTo(file));

                plan.SelectMatches();
                settings.mass += 1f;
                Draw(window);
                Assert.That(window.Rebind, Is.SameAs(plan));
                Assert.That(window.Rebind.SelectedCount, Is.GreaterThan(0));

                settings.modelPrefab = UniqueModel("ModelC");
                Draw(window);
                Assert.That(window.Rebind.SelectedCount, Is.EqualTo(0));

                settings.modelPrefab = _a;
                Draw(window);
                Assert.That(window.Rebind, Is.Null);
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void 共通の検証が見ない旧参照だけでも検証はErrorを出し生成は設定を保存せずに止まる()
        {
            Settings settings = PlainSettings();
            string path = TestWorkspace.Save(settings);
            string file = TestWorkspace.Hash(path);
            settings.leftExtraWheels = new[] { _b.transform.Find("LeftExtra") };
            EditorUtility.SetDirty(settings);
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                var serialized = new SerializedObject(window);
                serialized.FindProperty("settings").objectReferenceValue = settings;
                serialized.ApplyModifiedPropertiesWithoutUndo();

                window.Validate();
                Assert.That(window.Messages, Has.Some.Contains("今のモデルにない部位"));
                Assert.That(window.Messages, Has.None.Contains("書き込めます"));
                Assert.That(window.Messages, Has.None.Contains("生成できます"));

                window.Generate();
                Assert.That(window.Messages.Single(), Does.StartWith("Error 生成").And.Contain("今のモデルにない部位"));
            }
            finally
            {
                Object.DestroyImmediate(window);
            }

            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(file), "設定を保存していない");
            Assert.That(EditorUtility.IsDirty(settings), Is.True);
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath) == null, Is.True, "Prefab を作っていない");
        }

        private static void Draw(YakimaTankSetupWindow window)
        {
            window.SendEvent(new Event { type = EventType.Layout });
            window.SendEvent(new Event { type = EventType.Repaint });
        }

        /// <summary>転輪の名前が左右それぞれ Wheel1〜3（後ろから前）で、パスに番号が付かないモデル。</summary>
        private GameObject UniqueModel(string name)
        {
            return TestWorkspace.EditModel(_workspace.CreateModel(name, withEffectParts: true), root =>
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

        /// <summary>名前はそのままで、左の後ろの輪と前の輪の位置を入れ替える。</summary>
        private static void SwapLeftEnds(Transform root)
        {
            Transform first = root.Find("Left/Wheel1");
            Transform last = root.Find("Left/Wheel3");
            (first.localPosition, last.localPosition) = (last.localPosition, first.localPosition);
        }

        private Settings PlainSettings(string name = "Settings")
        {
            return _workspace.CreateSettings(_a, name);
        }

        /// <summary>画面に出さない要素・素材・配置まで埋めた、A の設定。</summary>
        private Settings FullSettings()
        {
            Settings settings = PlainSettings();
            Transform turret = _a.transform.Find(TestWorkspace.TurretPath);
            Transform barrel = _a.transform.Find(TestWorkspace.BarrelPath);
            settings.leftWheels = new[] { settings.leftWheels[1], settings.leftWheels[0], settings.leftWheels[2] };
            settings.turrets = new[]
            {
                new YakimaTankTurretEntry { turret = turret, barrel = barrel, muzzle = barrel },
                new YakimaTankTurretEntry { turret = turret, barrel = barrel }
            };
            settings.armorZones = new[] { new YakimaTankArmorZone { part = _a.transform.Find("Hull"), value = 12f } };
            settings.leftExtraWheels = TestWorkspace.Children(_a.transform.Find("LeftExtra"));
            settings.rightExtraWheels = TestWorkspace.Children(_a.transform.Find("RightExtra"));
            settings.leftTrackTarget = _a.transform.Find(TestWorkspace.LeftTrackPath).GetComponent<SkinnedMeshRenderer>();
            settings.rightTrackTarget = _a.transform.Find(TestWorkspace.RightTrackPath).GetComponent<SkinnedMeshRenderer>();
            settings.leftTrackClip = _workspace.CreateTrackClip("Hand", 1f, TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, "old"));
            settings.leftTrackCycleMeters = 0.4f;
            settings.fireClip = _workspace.CreateAudioClip("Fire");
            settings.muzzleFlashPrefab = _workspace.CreateEffectPrefab("Flash");
            settings.mass = 1234f;
            settings.placementId = "placement";
            settings.hasPlacement = true;
            settings.placementPosition = Vector3.one;
            TestWorkspace.Save(settings);
            return settings;
        }

        /// <summary>画面と同じく、モデルの変更を 1 つの Undo にする。</summary>
        private static void SetModel(Settings settings, GameObject model)
        {
            Undo.IncrementCurrentGroup();
            var serialized = new SerializedObject(settings);
            serialized.FindProperty(nameof(Settings.modelPrefab)).objectReferenceValue = model;
            serialized.ApplyModifiedProperties();
            Undo.IncrementCurrentGroup();
        }

        private static YakimaTankModelRebind SelectedPlan(Settings settings)
        {
            YakimaTankModelRebind plan = YakimaTankModelRebind.Create(settings);
            plan.SelectMatches();
            Assert.That(plan.SelectedCount, Is.GreaterThan(0), "選んだ行がない（判定にならない）\n" + Describe(plan));
            return plan;
        }

        /// <summary>結び直した参照だけを旧値に戻した写しの中身。参照のほかが変わっていなければ、反映の前と同じになる。</summary>
        private static string WithOldReferences(Settings settings, YakimaTankModelRebind plan)
        {
            Settings copy = Object.Instantiate(settings);
            try
            {
                copy.name = settings.name;
                var serialized = new SerializedObject(copy);
                foreach (YakimaTankRebindItem item in plan.Items)
                {
                    YakimaTankPartFields.Find(serialized, item.Field).objectReferenceInstanceIDValue = item.OldId;
                }

                serialized.ApplyModifiedPropertiesWithoutUndo();
                return EditorJsonUtility.ToJson(copy);
            }
            finally
            {
                Object.DestroyImmediate(copy);
            }
        }

        private static void AssertReview(YakimaTankModelRebind plan, string field, string reason)
        {
            Assert.That(plan.Find(field).State, Is.EqualTo(State.Review), Describe(plan));
            Assert.That(plan.Find(field).Reason, Does.Contain(reason));
        }

        private static void AssertNotWritten(Settings settings, YakimaTankModelRebind plan)
        {
            string before = EditorJsonUtility.ToJson(settings);
            Assert.That(YakimaTankModelRebind.Apply(plan), Is.Not.Null, Describe(plan));
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
        }

        private static string Describe(YakimaTankModelRebind plan)
        {
            return string.Join("\n", plan.Items.Select(item => $"{item.State} {item.Field}: {item.OldModel} {item.OldPath} {item.Reason}"));
        }
    }
}
