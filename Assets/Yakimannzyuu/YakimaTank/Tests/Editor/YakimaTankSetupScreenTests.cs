using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;
using Sides = Yakimannzyuu.YakimaTank.Editor.YakimaTankTrackSides;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>セットアップ画面の、描画に依存しない判定と書き込み。画面の見た目は人が確かめる。</summary>
    public sealed class YakimaTankSetupScreenTests
    {
        /// <summary>今の版の画面に編集欄を出さない項目（車両構成・版・配置）。</summary>
        private static readonly string[] HiddenFields =
        {
            "schemaVersion", "driveType", "seatRoles", "armorZones",
            "placementId", "hasPlacement", "placementPosition", "placementRotation"
        };

        private static readonly YakimaTankSetupStep[] Steps = (YakimaTankSetupStep[])Enum.GetValues(typeof(YakimaTankSetupStep));

        private TestWorkspace _workspace;
        private GameObject _model;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _model = _workspace.CreateModel(withEffectParts: true);
        }

        [TearDown]
        public void TearDown()
        {
            _workspace.Dispose();
        }

        [Test]
        public void 画面に出す設定の項目はすべて表に1回だけあり手順と日本語の名前を持つ()
        {
            string[] fields = typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance).Select(field => field.Name).ToArray();
            string[] shown = YakimaTankFieldLabels.Fields.Where(field => field.Step != null).Select(field => field.Name).ToArray();

            Assert.That(shown, Is.EquivalentTo(fields.Except(HiddenFields)));
            Assert.That(YakimaTankFieldLabels.Fields.Select(field => field.Name), Is.Unique);
            Assert.That(YakimaTankFieldLabels.Fields.Select(field => field.Name), Is.SubsetOf(fields));
            foreach (YakimaTankFieldInfo field in YakimaTankFieldLabels.Fields)
            {
                Assert.That(field.Label, Is.Not.Null.And.Not.Empty, field.Name);
                Assert.That(YakimaTankFieldLabels.Label(field.Name, true), Is.EqualTo(field.Name));
                Assert.That(YakimaTankFieldLabels.Label(field.Name, false), Does.StartWith(field.Label));
            }
        }

        [Test]
        public void 演出の25項目は手順1の参照4項目と手順6の21項目に分かれる()
        {
            var byStep = TestWorkspace.AddedEffectsInVersion7.ToLookup(YakimaTankFieldLabels.StepOf);

            Assert.That(byStep[YakimaTankSetupStep.Model], Is.EquivalentTo(new[] { "leftExtraWheels", "rightExtraWheels", "leftTrackTarget", "rightTrackTarget" }));
            Assert.That(byStep[YakimaTankSetupStep.Effects].Count(), Is.EqualTo(21));
            Assert.That(YakimaTankFieldLabels.In(YakimaTankSetupStep.Effects).Select(field => field.Section).Distinct(),
                Is.EqualTo(new[] { "輪", "履帯", "エンジン音", "発射", "着弾", "破壊" }));
        }

        [TestCase("mass", "質量（kg）", YakimaTankSetupStep.Drive)]
        [TestCase("damage", "1 発のダメージ", YakimaTankSetupStep.Life)]
        [TestCase("turrets[0].barrel", "砲塔 1・砲身", YakimaTankSetupStep.Model)]
        [TestCase("turrets[1].muzzle", "砲塔 2・砲口", YakimaTankSetupStep.Model)]
        [TestCase("leftWheels[1]", "左の転輪 2", YakimaTankSetupStep.Model)]
        public void 日本語は名前と単位と1からの番号でネイティブは変数名のまま出す(string name, string japanese, object step)
        {
            Assert.That(YakimaTankFieldLabels.Label(name, false), Is.EqualTo(japanese));
            Assert.That(YakimaTankFieldLabels.Label(name, true), Is.EqualTo(name));
            Assert.That(YakimaTankFieldLabels.StepOf(name), Is.EqualTo(step));
        }

        [TestCase("unknownField")]
        [TestCase("unknownList[0]")]
        [TestCase("unknownList[0].part")]
        [TestCase("turrets[0].unknown")]
        [TestCase("")]
        public void 表にない項目はどちらの表示でも変数名を出す(string name)
        {
            Assert.That(YakimaTankFieldLabels.Label(name, false), Is.EqualTo(name));
            Assert.That(YakimaTankFieldLabels.Label(name, true), Is.EqualTo(name));
        }

        [Test]
        public void 新しい設定の変更の数はどの手順も0で数値を変えた手順だけが増え参照は数えない()
        {
            Settings settings = NewSettings();
            Assert.That(Steps.Select(step => Changed(settings, step)), Is.All.EqualTo(0));

            settings.mass += 1f;
            settings.centerOfMassOffset = Vector3.up;
            settings.invertLeftWheels = true;
            settings.fireClip = _workspace.CreateAudioClip("Fire");
            settings.outputPrefabPath = "Assets/Other.prefab";
            settings.modelRotation = Vector3.up;

            Assert.That(Changed(settings, YakimaTankSetupStep.Drive), Is.EqualTo(2));
            Assert.That(Changed(settings, YakimaTankSetupStep.Effects), Is.EqualTo(1), "参照は数えない");
            Assert.That(Steps.Where(step => step != YakimaTankSetupStep.Drive && step != YakimaTankSetupStep.Effects)
                .Select(step => Changed(settings, step)), Is.All.EqualTo(0));
        }

        [Test]
        public void 既定に戻すとその手順の数値だけが戻り参照と配置とほかの手順は残りUndo1回で戻る()
        {
            Settings settings = _workspace.CreateSettings(_model);
            AudioClip fire = _workspace.CreateAudioClip("Fire");
            settings.fireClip = fire;
            settings.leftWheelAxis = Vector3.up;
            settings.animateRoadWheels = true;
            settings.leftTrackCycleMeters = 2.5f;
            settings.mass = 1234f;
            settings.placementId = "placement";
            settings.placementPosition = Vector3.one;
            var serialized = new SerializedObject(settings);

            Assert.That(YakimaTankSettingsDefaults.Reset(serialized, YakimaTankSetupStep.Effects), Is.EqualTo(3));

            Assert.That(Changed(settings, YakimaTankSetupStep.Effects), Is.EqualTo(0));
            Assert.That(settings.leftWheelAxis, Is.EqualTo(Vector3.right));
            Assert.That(settings.animateRoadWheels, Is.False);
            Assert.That(settings.leftTrackCycleMeters, Is.EqualTo(1f));
            Assert.That(settings.fireClip, Is.SameAs(fire));
            Assert.That(settings.mass, Is.EqualTo(1234f));
            Assert.That(settings.placementId, Is.EqualTo("placement"));
            Assert.That(settings.placementPosition, Is.EqualTo(Vector3.one));

            Undo.PerformUndo();

            Assert.That(settings.leftWheelAxis, Is.EqualTo(Vector3.up));
            Assert.That(settings.animateRoadWheels, Is.True);
            Assert.That(settings.leftTrackCycleMeters, Is.EqualTo(2.5f));
            Assert.That(settings.mass, Is.EqualTo(1234f));
        }

        [Test]
        public void 今のモデルにない参照は欄を開いただけでは変わらず選び直したときだけ変わる()
        {
            GameObject other = _workspace.CreateModel("OtherTank");
            Settings settings = _workspace.CreateSettings(_model);
            Transform old = other.transform.Find("Hull");
            settings.body = old;
            var serialized = new SerializedObject(settings);
            SerializedProperty body = serialized.FindProperty(nameof(Settings.body));
            Transform[] nodes = _model.GetComponentsInChildren<Transform>(true);

            var choices = new YakimaTankReferenceChoices(body, nodes, nodes.Select(node => node.name).ToArray());

            Assert.That(choices.IsUnresolved, Is.True);
            StringAssert.Contains(old.name, choices.Options[choices.Index]);
            Assert.That(choices.Assign(body, choices.Index), Is.False);
            Assert.That(serialized.hasModifiedProperties, Is.False);

            Transform hull = _model.transform.Find("Hull");
            Assert.That(choices.Assign(body, Array.IndexOf(nodes, hull) + 1), Is.True);
            serialized.ApplyModifiedProperties();
            Assert.That(settings.body, Is.SameAs(hull));
        }

        [Test]
        public void 参照先のアセットが消えていてもなしとは区別し今の行のままなら書かない()
        {
            Settings settings = _workspace.CreateSettings(_model);
            AudioClip clip = _workspace.CreateAudioClip("Removed");
            settings.fireClip = clip;
            AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(clip));
            var serialized = new SerializedObject(settings);
            SerializedProperty property = serialized.FindProperty(nameof(Settings.fireClip));
            Assert.That(property.objectReferenceValue == null, Is.True, "参照先が消えていない（判定にならない）");

            var choices = new YakimaTankReferenceChoices(property, new Object[0], new string[0]);

            Assert.That(choices.IsUnresolved, Is.True);
            Assert.That(choices.Index, Is.Not.EqualTo(0));
            Assert.That(choices.Assign(property, choices.Index), Is.False);
            Assert.That(choices.Assign(property, 0), Is.True, "「なし」を選べば外せる");
        }

        [Test]
        public void 砲塔の欄は選んだときに初めて1組を作りほかの欄と2組目を変えない()
        {
            Settings settings = _workspace.CreateSettings(_model);
            Transform turret = _model.transform.Find(TestWorkspace.TurretPath);
            Transform barrel = _model.transform.Find(TestWorkspace.BarrelPath);
            Transform hull = _model.transform.Find("Hull");
            settings.turrets = new YakimaTankTurretEntry[0];

            Assert.That(YakimaTankPartFields.Assign(settings, YakimaTankSetupValidator.BarrelField, barrel), Is.Not.Null, "砲塔より先に砲身は選べない");
            Assert.That(settings.turrets, Is.Empty);

            Assert.That(YakimaTankPartFields.Assign(settings, YakimaTankSetupValidator.TurretField, turret), Is.Null);
            Assert.That(YakimaTankPartFields.Assign(settings, YakimaTankSetupValidator.BarrelField, barrel), Is.Null);
            Assert.That(settings.turrets, Has.Length.EqualTo(1));
            Assert.That(settings.turrets[0].turret, Is.SameAs(turret));
            Assert.That(settings.turrets[0].barrel, Is.SameAs(barrel));
            Assert.That(settings.turrets[0].muzzle == null, Is.True);

            settings.turrets = new[]
            {
                new YakimaTankTurretEntry { turret = turret, barrel = barrel, muzzle = barrel },
                new YakimaTankTurretEntry { turret = hull, barrel = turret }
            };
            Assert.That(YakimaTankPartFields.Assign(settings, YakimaTankSetupValidator.BarrelField, hull), Is.Null);
            Assert.That(settings.turrets, Has.Length.EqualTo(2));
            Assert.That(settings.turrets[0].turret, Is.SameAs(turret));
            Assert.That(settings.turrets[0].barrel, Is.SameAs(hull));
            Assert.That(settings.turrets[0].muzzle, Is.SameAs(barrel));
            Assert.That(settings.turrets[1].turret, Is.SameAs(hull));
            Assert.That(settings.turrets[1].barrel, Is.SameAs(turret));
        }

        [Test]
        public void 輪の一覧は末尾に足し真ん中の行を外しても置き換えてもほかの行の順番を保つ()
        {
            Settings settings = _workspace.CreateSettings(_model);
            Transform[] wheels = settings.leftWheels.ToArray();
            Transform added = _model.transform.Find("LeftExtra").GetChild(0);
            Transform replaced = _model.transform.Find("LeftExtra").GetChild(1);

            Assert.That(YakimaTankPartFields.Assign(settings, nameof(Settings.leftWheels), added), Is.Null);
            var serialized = new SerializedObject(settings);
            SerializedProperty list = serialized.FindProperty(nameof(Settings.leftWheels));
            Assert.That(YakimaTankPartFields.NameOf(list.GetArrayElementAtIndex(1)), Is.EqualTo("leftWheels[1]"));
            YakimaTankPartFields.RemoveElement(list, 1);
            serialized.ApplyModifiedProperties();
            Assert.That(settings.leftWheels, Is.EqualTo(new[] { wheels[0], wheels[2], added }));

            Assert.That(YakimaTankPartFields.Assign(settings, "leftWheels[1]", replaced), Is.Null);
            Assert.That(settings.leftWheels, Is.EqualTo(new[] { wheels[0], replaced, added }));
        }

        [Test]
        public void 候補をまとめて入れるとUndo1回で元に戻る()
        {
            Settings settings = _workspace.CreateSettings(_model);
            Transform[] wheels = settings.leftWheels.ToArray();
            settings.leftWheels = new[] { wheels[1] };
            var candidates = new YakimaTankPartCandidates(_model, Vector3.zero);

            Assert.That(YakimaTankPartFields.Assign(settings, nameof(Settings.leftWheels),
                candidates.For(nameof(Settings.leftWheels), settings).Select(info => info.Part).ToArray()), Is.Null);
            Assert.That(settings.leftWheels.Take(1), Is.EqualTo(new[] { wheels[1] }), "先に入っていた輪は動かさない");
            Assert.That(settings.leftWheels.Skip(1), Is.SupersetOf(new[] { wheels[2], wheels[0] }));

            Undo.PerformUndo();
            Assert.That(settings.leftWheels, Is.EqualTo(new[] { wheels[1] }));
        }

        [Test]
        public void 薦める部位と輪の候補はボタンを押したときだけその欄に入り入れた後はボタンが消えUndoで戻る()
        {
            Settings settings = NewSettings();
            settings.modelPrefab = _model;
            TestWorkspace.Save(settings);
            string before = EditorJsonUtility.ToJson(settings);
            WithWindow(settings, (window, _) =>
            {
                window.ShowPopup();
                try
                {
                    window.position = new Rect(20f, 20f, 760f, 1100f);
                    window.Focus();
                    Show(window, nameof(Settings.body));
                    Assert.That(window.IsRowVisible(YakimaTankSetupWindow.OfferRow(nameof(Settings.body))), Is.True);
                    Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before), "出すだけでは書かない");

                    PressOffer(window, nameof(Settings.body));
                    Assert.That(settings.body, Is.SameAs(_model.transform.Find("Hull")));
                    Assert.That(settings.turrets, Is.Empty);
                    Assert.That(settings.leftWheels, Is.Empty);
                    Assert.That(window.IsRowVisible(YakimaTankSetupWindow.OfferRow(nameof(Settings.body))), Is.False);

                    Undo.PerformUndo();
                    Assert.That(settings.body == null, Is.True);

                    Transform[] wheels = new YakimaTankPartCandidates(_model, Vector3.zero).ToAdd(nameof(Settings.leftWheels), settings).Parts.Select(info => info.Part).ToArray();
                    Show(window, nameof(Settings.leftWheels));
                    PressOffer(window, nameof(Settings.leftWheels));
                    Assert.That(settings.leftWheels, Is.EqualTo(wheels).And.Not.Empty);
                    Assert.That(settings.rightWheels, Is.Empty);
                    Assert.That(window.IsRowVisible(YakimaTankSetupWindow.OfferRow(nameof(Settings.leftWheels))), Is.False, "入れる物がなければボタンを出さない");
                    Undo.PerformUndo();
                    Assert.That(settings.leftWheels, Is.Empty);

                    Show(window, YakimaTankSetupValidator.TurretField);
                    PressOffer(window, YakimaTankSetupValidator.TurretField);
                    Assert.That(settings.turrets, Has.Length.EqualTo(1), "砲塔が 0 組でも、押せば 1 組目を作る");
                    Assert.That(settings.turrets[0].turret, Is.SameAs(_model.transform.Find(TestWorkspace.TurretPath)));
                    Assert.That(settings.turrets[0].barrel == null, Is.True);
                }
                finally
                {
                    GUIUtility.keyboardControl = 0;
                    window.Close();
                }
            });
        }

        [Test]
        public void 候補が多ければ5個までボタンを出し押したボタンの部位だけが入る()
        {
            TestWorkspace.EditModel(_model, root =>
            {
                for (int number = 0; number < 6; number++)
                {
                    Object.Instantiate(root.Find("Left").GetChild(0), root).name = "BodyPart" + number;
                }
            });
            Settings settings = NewSettings();
            settings.modelPrefab = _model;
            var options = new YakimaTankPartCandidates(_model, Vector3.zero).Recommend(nameof(Settings.body), settings).Options;
            Assert.That(options.Count, Is.EqualTo(7), "前提");
            WithWindow(settings, (window, _) =>
            {
                window.ShowPopup();
                try
                {
                    window.position = new Rect(20f, 20f, 760f, 1100f);
                    window.Focus();
                    Show(window, nameof(Settings.body));
                    Assert.That(Enumerable.Range(0, 7).Select(index => window.IsRowVisible(YakimaTankSetupWindow.OfferRow(nameof(Settings.body), index))),
                        Is.EqualTo(new[] { true, true, true, true, true, false, false }));

                    PressOffer(window, nameof(Settings.body), 2);
                    Assert.That(settings.body, Is.SameAs(options[2].Info.Part));
                }
                finally
                {
                    GUIUtility.keyboardControl = 0;
                    window.Close();
                }
            });
        }

        private static void Show(YakimaTankSetupWindow window, string field)
        {
            window.GoTo(field);
            for (int count = 0; count < 2; count++)
            {
                window.SendEvent(new Event { type = EventType.Layout });
                window.SendEvent(new Event { type = EventType.Repaint });
            }
        }

        private static void PressOffer(YakimaTankSetupWindow window, string field, int index = 0)
        {
            Press(window, window.PointOf(YakimaTankSetupWindow.OfferRow(field, index)));
        }

        private static void Press(YakimaTankSetupWindow window, Vector2 point)
        {
            window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = point });
            window.SendEvent(new Event { type = EventType.MouseUp, mousePosition = point });
            window.SendEvent(new Event { type = EventType.Layout });
            window.SendEvent(new Event { type = EventType.Repaint });
        }

        [Test]
        public void 今のモデルにない部位となくなった欄へは書かず理由を返す()
        {
            Settings settings = _workspace.CreateSettings(_model);
            Transform other = _workspace.CreateModel("OtherTank").transform.Find("Hull");
            Transform hull = _model.transform.Find("Hull");
            string before = EditorJsonUtility.ToJson(settings);

            Assert.That(YakimaTankPartFields.Assign(settings, nameof(Settings.body), other), Is.Not.Null);
            Assert.That(YakimaTankPartFields.Assign(settings, "leftWheels[3]", hull), Is.Not.Null);
            Assert.That(YakimaTankPartFields.Assign(settings, "turrets[1].turret", hull), Is.Not.Null);

            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
        }

        [Test]
        public void 旧モデルの参照と消えた部位への参照はなしと区別し見せるだけでは書かない()
        {
            GameObject other = _workspace.CreateModel("OtherTank");
            Settings settings = _workspace.CreateSettings(_model);
            settings.body = other.transform.Find("Hull");
            settings.FirstTurret.muzzle = AddTip(other).transform.Find(TestWorkspace.BarrelPath + "/Tip");
            Assert.That(settings.FirstTurret.muzzle != null, Is.True, "砲口がない（判定にならない）");
            TestWorkspace.EditModel(other, root => Object.DestroyImmediate(root.Find(TestWorkspace.BarrelPath + "/Tip").gameObject));
            var serialized = new SerializedObject(settings);
            SerializedProperty muzzle = serialized.FindProperty("turrets.Array.data[0].muzzle");

            (string text, bool unresolved) = YakimaTankPartFields.Describe(serialized.FindProperty(nameof(Settings.body)), _model);
            Assert.That(unresolved, Is.True);
            Assert.That(text, Does.Contain("OtherTank").And.Contain("Hull"));
            Assert.That(YakimaTankPartFields.Describe(muzzle, _model).IsUnresolved, Is.True);
            Assert.That(YakimaTankPartFields.Describe(serialized.FindProperty("leftWheels.Array.data[1]"), _model), Is.EqualTo(("Left/Wheel[1]", false)));
            Assert.That(serialized.hasModifiedProperties, Is.False);

            muzzle.objectReferenceInstanceIDValue = 0;
            serialized.ApplyModifiedProperties();
            Assert.That(YakimaTankMuzzle.Problem(settings), Is.Null, "明示して外せば未指定に戻る");
        }

        [Test]
        public void 欄の今の参照は並べ替えと空と範囲外を区別できる()
        {
            Settings settings = _workspace.CreateSettings(_model);
            int before = YakimaTankPartFields.CurrentId(settings, "leftWheels[1]");
            Assert.That(before, Is.EqualTo(settings.leftWheels[1].GetInstanceID()));

            Array.Reverse(settings.leftWheels, 0, 2);

            Assert.That(YakimaTankPartFields.CurrentId(settings, "leftWheels[1]"), Is.Not.EqualTo(before));
            Assert.That(YakimaTankPartFields.CurrentId(settings, "leftWheels[9]"), Is.EqualTo(0));
            Assert.That(YakimaTankPartFields.CurrentId(settings, YakimaTankSetupValidator.MuzzleField), Is.EqualTo(0));
        }

        [TestCase("mass", YakimaTankSetupStep.Drive)]
        [TestCase("turrets[0].barrel", YakimaTankSetupStep.Model)]
        [TestCase("turrets[0].muzzle", YakimaTankSetupStep.Model)]
        [TestCase("leftWheels[2]", YakimaTankSetupStep.Model)]
        [TestCase("leftWheels", YakimaTankSetupStep.Model)]
        [TestCase("rightTrackClip", YakimaTankSetupStep.Effects)]
        public void 識別子から行のある手順へ移り設定は変えない(string identifier, object step)
        {
            Settings settings = _workspace.CreateSettings(_model);
            settings.turrets = new YakimaTankTurretEntry[0];
            string before = EditorJsonUtility.ToJson(settings);

            WithWindow(settings, (window, serialized) =>
            {
                Assert.That(window.GoTo(identifier), Is.True);
                serialized.Update();
                Assert.That((YakimaTankSetupStep)serialized.FindProperty("step").intValue, Is.EqualTo(step));
            });

            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
        }

        [TestCase("")]
        [TestCase("unknownField")]
        [TestCase("Left/Wheel[0]")]
        [TestCase("leftWheels[3]")]
        [TestCase("leftWheels[0].turret")]
        [TestCase("mass[0]")]
        [TestCase("turrets[0]")]
        [TestCase("turrets[0].unknown")]
        [TestCase("turrets[1].turret")]
        [TestCase("seatRoles")]
        public void ない識別子と範囲外の番号と編集欄のない項目では手順を変えず理由を返す(string identifier)
        {
            Settings settings = _workspace.CreateSettings(_model);
            Assert.That(YakimaTankFieldLabels.TryLocate(new SerializedObject(settings), identifier, out _, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);

            WithWindow(settings, (window, serialized) =>
            {
                window.GoTo("mass");
                Assert.That(window.GoTo(identifier), Is.False);
                serialized.Update();
                Assert.That((YakimaTankSetupStep)serialized.FindProperty("step").intValue, Is.EqualTo(YakimaTankSetupStep.Drive));
            });
        }

        [Test]
        public void 開いて描いただけでは砲塔が0組でも2組でも旧参照があっても設定を変えない()
        {
            GameObject other = AddTip(_workspace.CreateModel("OtherTank"));
            Settings settings = _workspace.CreateSettings(_model);
            YakimaTankTurretEntry entry = settings.FirstTurret;
            Transform tip = other.transform.Find(TestWorkspace.BarrelPath + "/Tip");
            Transform[] wheels = { settings.leftWheels[0], other.transform.Find("Right"), tip, null };
            YakimaTankTurretEntry[] missing = { new YakimaTankTurretEntry { turret = entry.turret, barrel = entry.barrel, muzzle = tip } };
            foreach (YakimaTankTurretEntry[] turrets in new[]
                     {
                         new YakimaTankTurretEntry[0],
                         new[] { entry, new YakimaTankTurretEntry { turret = other.transform.Find(TestWorkspace.TurretPath) } },
                         new[] { new YakimaTankTurretEntry { turret = entry.turret, barrel = entry.barrel, muzzle = other.transform.Find(TestWorkspace.BarrelPath) } },
                         missing
                     })
            {
                settings.turrets = turrets;
                settings.leftWheels = wheels;
                settings.body = other.transform.Find("Hull");
                if (turrets == missing)
                {
                    TestWorkspace.EditModel(other, root => Object.DestroyImmediate(root.Find(TestWorkspace.BarrelPath + "/Tip").gameObject));
                    Assert.That(YakimaTankMuzzle.Problem(settings), Does.Contain("見つかりません"), "参照が欠けていない（判定にならない）");
                }

                string path = TestWorkspace.Save(settings);
                string before = TestWorkspace.Hash(path);
                string json = EditorJsonUtility.ToJson(settings);

                Draw(settings);

                Assert.That(settings.turrets, Has.Length.EqualTo(turrets.Length));
                Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(json));
                Assert.That(EditorUtility.IsDirty(settings), Is.False);
                Assert.That(TestWorkspace.Hash(path), Is.EqualTo(before));
            }
        }

        /// <summary>ウィンドウを実際に出して、手順 1 を 1 回描く。描画の中の例外もここで失敗にする。</summary>
        private static void Draw(Settings settings)
        {
            WithWindow(settings, (window, _) =>
            {
                window.ShowPopup();
                try
                {
                    window.position = new Rect(0f, 0f, 700f, 700f);
                    window.SendEvent(new Event { type = EventType.Layout });
                    window.SendEvent(new Event { type = EventType.Repaint });
                    Assert.That(window.HasDrawnParts, Is.True, "描いていない（判定にならない）");

                    window.OpenCheck("leftWheels[0]", settings.leftWheels[0]);
                    window.SendEvent(new Event { type = EventType.Layout });
                    window.SendEvent(new Event { type = EventType.Repaint });
                }
                finally
                {
                    window.Close();
                }
            });
        }

        private static GameObject AddTip(GameObject model)
        {
            return TestWorkspace.EditModel(model, root => new GameObject("Tip").transform.SetParent(root.Find(TestWorkspace.BarrelPath), false));
        }

        [TestCase(479f, true)]
        [TestCase(480f, false)]
        public void 幅が480未満なら手順をポップアップに畳む(float width, bool narrow)
        {
            Assert.That(YakimaTankSetupWindow.IsNarrow(width), Is.EqualTo(narrow));
        }

        [TestCase("Root/Body/Wheel", 15f, "Root/Body/Wheel")]
        [TestCase("Root/Body/Wheel", 14f, "…/Body/Wheel")]
        [TestCase("Root/Body/Wheel", 11f, "…/Wheel")]
        [TestCase("Root/Body/Wheel", 3f, "…/Wheel")]
        [TestCase("LongWheelName", 3f, "LongWheelName")]
        public void 欄に収まらないパスは前から省き末尾の部位の名前を残す(string path, float width, string expected)
        {
            Assert.That(YakimaTankSetupWindow.ShortenPath(path, width, text => text.Length), Is.EqualTo(expected));
        }

        [Test]
        public void 部位のパスが欄に収まらない幅だけ欄に末尾を下に全文を出し設定は変えない()
        {
            (Settings settings, string path) = LongPathSettings();
            string before = EditorJsonUtility.ToJson(settings);
            GUIStyle style = EditorGUIUtility.GetBuiltinSkin(EditorSkin.Inspector).GetStyle("MiniPullDown");
            WithWindow(settings, (window, _) =>
            {
                window.ShowPopup();
                try
                {
                    foreach (float width in new[] { 400f, 479f, 480f, 610f, 700f, 760f, 800f, 850f, 900f, 950f, 1000f, 1400f })
                    {
                        window.position = new Rect(20f, 20f, width, 1000f);
                        Show(window, nameof(Settings.body));
                        foreach ((string field, string full) in new[] { (nameof(Settings.body), path), ("leftWheels[0]", "Left/Wheel[0]") })
                        {
                            string at = $"幅 {width}・{field}";
                            (string shown, float room) = window.ShownPath(field);
                            Assert.That(shown, Does.EndWith(full.Substring(full.LastIndexOf('/'))), at);
                            Assert.That(shown == full, Is.EqualTo(style.CalcSize(new GUIContent(full)).x <= room), $"収まるかと省くかが合わない。{at}・欄 {room}");
                            if (shown != full)
                            {
                                Assert.That(shown, Does.StartWith("…/"), at);
                                Assert.That(window.FullPath(field), Is.EqualTo(full), "切れたのに全文がない。" + at);
                            }
                        }

                        if (width <= 610f)
                        {
                            Assert.That(window.FullPath(nameof(Settings.body)), Is.EqualTo(path), "幅 " + width);
                        }

                        // 480 は手順を左に並べる最小の幅で、短いパスも収まらない。
                        if (width != 480f)
                        {
                            Assert.That(window.ShownPath("leftWheels[0]").Text, Is.EqualTo("Left/Wheel[0]"), "幅 " + width);
                            Assert.That(window.FullPath("leftWheels[0]"), Is.Null, "収まるパスには行を足さない。幅 " + width);
                        }
                    }

                    Assert.That(window.ShownPath(nameof(Settings.body)).Text, Is.EqualTo(path), "広い幅");
                    Assert.That(window.FullPath(nameof(Settings.body)), Is.Null, "広い幅");
                }
                finally
                {
                    window.Close();
                }
            });

            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
        }

        [Test]
        public void 履帯の対象のパスも手順1と6で欄に収まらなければ全文を出す()
        {
            (Settings settings, string path) = LongTrackSettings();
            WithWindow(settings, (window, _) =>
            {
                window.ShowPopup();
                try
                {
                    foreach (string row in new[] { nameof(Settings.leftTrackTarget), nameof(Settings.leftTrackClip) })
                    {
                        window.position = new Rect(20f, 20f, 610f, 1000f);
                        Show(window, row);
                        Assert.That(window.FullPath(nameof(Settings.leftTrackTarget)), Is.EqualTo("Model/" + path), row);
                        window.position = new Rect(20f, 20f, 1400f, 1000f);
                        Show(window, row);
                        Assert.That(window.FullPath(nameof(Settings.leftTrackTarget)), Is.Null, row);
                    }
                }
                finally
                {
                    window.Close();
                }
            });
        }

        [Test]
        public void クリップ作成で選んだ対象のパスも欄に収まらない幅だけ全文を出す()
        {
            (Settings settings, string path) = LongTrackSettings();
            const string row = "create:" + nameof(Settings.leftTrackTarget);
            WithPopup(settings, 610f, 1000f, window =>
            {
                Show(window, nameof(Settings.leftTrackClip));
                Assert.That(window.FullPath(row), Is.EqualTo("Model/" + path), "狭い幅");
                window.position = new Rect(20f, 20f, 1400f, 1000f);
                Show(window, nameof(Settings.leftTrackClip));
                Assert.That(window.FullPath(row), Is.Null, "広い幅");
            }, showTrackCreation: true);
        }

        [Test]
        public void 全文を出すかを決める幅の見積もりはどの幅でも実際の欄より広くならない()
        {
            Settings settings = LongTrackSettings().Settings;
            WithPopup(settings, 610f, 1000f, window =>
            {
                var problems = new System.Collections.Generic.List<string>();
                foreach (float height in new[] { 500f, 1000f })
                {
                    foreach (float width in new[] { 360f, 400f, 440f, 479f, 480f, 520f, 560f, 610f, 660f, 720f, 725f, 760f, 900f, 1100f, 1400f })
                    {
                        window.position = new Rect(20f, 20f, width, height);
                        Show(window, nameof(Settings.body));
                        Check(nameof(Settings.body));
                        Check("leftWheels[0]");
                        Check(nameof(Settings.leftTrackTarget));
                        Show(window, nameof(Settings.leftTrackClip));
                        Check(nameof(Settings.leftTrackTarget));
                        Check("create:" + nameof(Settings.leftTrackTarget));

                        void Check(string row)
                        {
                            (float estimated, float actual) = window.FieldRoom(row);
                            if (estimated > actual)
                            {
                                problems.Add($"{width}×{height} {row}：見積もり {estimated}・実際 {actual}");
                            }
                        }
                    }
                }

                Assert.That(problems, Is.Empty, string.Join("\n", problems));
            }, showTrackCreation: true);
        }

        [Test]
        public void 全文の行は区切りのない長い名前も字下げした輪の行も折り返した高さをすべて取る()
        {
            string name = new string('W', 120);
            TestWorkspace.EditModel(_model, root => new GameObject(name).transform.SetParent(root, false));
            Settings settings = _workspace.CreateSettings(_model);
            settings.body = _model.transform.Find(name);
            settings.leftWheels[0] = settings.body;
            GUIStyle style = EditorStyles.wordWrappedMiniLabel;
            WithPopup(settings, 610f, 1000f, window =>
            {
                for (float width = 480f; width <= 700f; width += 40f)
                {
                    window.position = new Rect(20f, 20f, width, 1000f);
                    Show(window, nameof(Settings.body));
                    foreach (string row in new[] { nameof(Settings.body), "leftWheels[0]" })
                    {
                        Vector2 size = window.FullPathSize(row);
                        Assert.That(size.y, Is.GreaterThan(style.lineHeight * 2f), $"折り返していない（判定にならない）。幅 {width}・{row}");
                        Assert.That(size.y, Is.GreaterThanOrEqualTo(style.CalcHeight(new GUIContent(name), size.x) - 0.5f), $"最後の行が切れる。幅 {width}・{row}");
                    }
                }
            });
        }

        [Test]
        public void 今のモデルにない参照は欄で省かず先頭の理由を残し全文を下に出す()
        {
            (Settings settings, string path) = LongPathSettings();
            settings.body = AddLongPath(_workspace.CreateModel("OtherTank"));
            string before = EditorJsonUtility.ToJson(settings);
            WithPopup(settings, 610f, 1000f, window =>
            {
                Show(window, nameof(Settings.body));
                string shown = window.ShownPath(nameof(Settings.body)).Text;
                Assert.That(shown, Does.StartWith("今のモデルにない参照：OtherTank").And.EndWith(path));
                Assert.That(window.FullPath(nameof(Settings.body)), Is.EqualTo(shown));
            });

            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
        }

        [Test]
        public void 全文が出ている輪の行でも外すボタンはその行だけを外し全文も消えUndoで戻る()
        {
            (Settings settings, string path) = LongPathSettings();
            settings.leftWheels[0] = settings.body;
            Transform[] wheels = settings.leftWheels.ToArray();
            WithPopup(settings, 610f, 1000f, window =>
            {
                window.Focus();
                Show(window, "leftWheels[0]");
                Assert.That(window.FullPath("leftWheels[0]"), Is.EqualTo(path), "全文が出ていない（判定にならない）");

                Press(window, window.RemoveButtonOf("leftWheels[0]"));
                Assert.That(settings.leftWheels, Is.EqualTo(wheels.Skip(1)));
                Assert.That(window.FullPath("leftWheels[0]"), Is.Null, "詰めた後の行に前の全文が残る");

                Undo.PerformUndo();
                Show(window, "leftWheels[0]");
                Assert.That(settings.leftWheels, Is.EqualTo(wheels));
                Assert.That(window.FullPath("leftWheels[0]"), Is.EqualTo(path));
            });
        }

        [Test]
        public void 履帯の対象は描き直しや手順の移動では調べ直さずモデルが変われば調べ直す()
        {
            Settings settings = _workspace.CreateSettings(AddTrackShapes(_model));
            settings.leftTrackTarget = _model.transform.Find(TestWorkspace.LeftTrackPath).GetComponent<SkinnedMeshRenderer>();
            WithPopup(settings, 610f, 1000f, window =>
            {
                Show(window, nameof(Settings.leftTrackClip));
                int scans = window.TrackTargetScans;
                Assert.That(scans, Is.GreaterThan(0), "調べていない（判定にならない）");
                Show(window, nameof(Settings.body));
                Show(window, nameof(Settings.leftTrackClip));
                Assert.That(window.TrackTargetScans, Is.EqualTo(scans));

                string renamed = "Track_" + new string('L', 100);
                TestWorkspace.EditModel(_model, root => root.Find(TestWorkspace.LeftTrackPath).name = renamed);
                Show(window, nameof(Settings.leftTrackClip));
                Assert.That(window.TrackTargetScans, Is.EqualTo(scans + 1));
                Assert.That(window.FullPath(nameof(Settings.leftTrackTarget)), Is.EqualTo("Model/" + renamed), "前に調べた名前が残る");
            });
        }

        /// <summary>設定を選んだウィンドウを出して使い、最後に閉じる。</summary>
        private static void WithPopup(Settings settings, float width, float height, Action<YakimaTankSetupWindow> use, bool showTrackCreation = false)
        {
            WithWindow(settings, (window, serialized) =>
            {
                serialized.Update();
                serialized.FindProperty("showTrackCreation").boolValue = showTrackCreation;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                window.ShowPopup();
                try
                {
                    window.position = new Rect(20f, 20f, width, height);
                    use(window);
                }
                finally
                {
                    GUIUtility.keyboardControl = 0;
                    window.Close();
                }
            });
        }

        /// <summary>左の履帯の対象が、深い階層にある設定。</summary>
        private (Settings Settings, string Path) LongTrackSettings()
        {
            (Settings settings, string path) = LongPathSettings();
            Mesh mesh = _workspace.CreateShapeMesh("LongTrack", "toward");
            TestWorkspace.EditModel(_model, root => root.Find(path).gameObject.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh);
            settings.leftTrackTarget = _model.transform.Find(path).GetComponent<SkinnedMeshRenderer>();
            return (settings, path);
        }

        private const string LongPath = "Armature_Main_Deform/Suspension_Assembly_Left_Front/RoadWheel_Carrier_Left_01/RoadWheel_Mesh_Left_01";

        private (Settings Settings, string Path) LongPathSettings()
        {
            Transform part = AddLongPath(_model);
            Settings settings = _workspace.CreateSettings(_model);
            settings.body = part;
            return (settings, LongPath);
        }

        /// <summary>モデルに <see cref="LongPath"/> の部位を足して返す。</summary>
        private static Transform AddLongPath(GameObject model)
        {
            TestWorkspace.EditModel(model, root =>
            {
                foreach (string name in LongPath.Split('/'))
                {
                    var part = new GameObject(name).transform;
                    part.SetParent(root, false);
                    root = part;
                }
            });
            return model.transform.Find(LongPath);
        }

        [Test]
        public void 履帯クリップを作らない側には理由を候補がある側には作る対象を出す()
        {
            GameObject model = AddTrackShapes(_model);
            TestWorkspace.EditModel(model, root => root.Find(TestWorkspace.LeftTrackPath).name = "BeltA");
            Settings settings = _workspace.CreateSettings(model);
            var targets = YakimaTankTrackClipGenerator.ListTargets(model);

            Assert.That(YakimaTankSetupWindow.TrackClipText(settings, targets, null, Sides.Left, null),
                Does.Contain("自動で作らない理由").And.Contain("BeltA").And.Contain("クリップ作成"));
            Assert.That(YakimaTankSetupWindow.TrackClipText(settings, targets, null, Sides.Right, null),
                Does.Contain("作成の候補").And.Contain(TestWorkspace.GeneratedRightTrackPath).And.Not.Contain("自動で作らない理由"));
            Assert.That(YakimaTankSetupWindow.TrackClipText(settings, targets, null, Sides.Right, new YakimaTankTrackClipChoice()),
                Does.Contain("自動で作らない理由").And.Contain("未選択"));

            WithWindow(settings, (window, _) =>
            {
                window.ShowPopup();
                window.SendEvent(new Event { type = EventType.Layout });
                Assert.That(window.GenerateNote, Does.Contain("左の履帯は作りません").And.Contain("手順 6").And.Not.Contain("右の履帯は作りません"));
            });
        }

        [Test]
        public void 履帯を作れる部位がないときは名前の重複とシェイプキーがないことで直し方を分ける()
        {
            const string needsShapes = "シェイプキーのある履帯を持つモデル";
            Settings settings = _workspace.CreateSettings(_model);
            Assert.That(YakimaTankSetupWindow.TrackClipText(settings, YakimaTankTrackClipGenerator.ListTargets(_model), null, Sides.Left, null),
                Does.Contain(needsShapes).And.Not.Contain("同じ階層"));

            TestWorkspace.EditModel(AddTrackShapes(_model), root =>
            {
                root.Find(TestWorkspace.LeftTrackPath).name = "Track";
                root.Find(TestWorkspace.RightTrackPath).name = "Track";
            });
            Assert.That(YakimaTankSetupWindow.TrackClipText(settings, YakimaTankTrackClipGenerator.ListTargets(_model), null, Sides.Left, null),
                Does.Contain("Model/Track").And.Contain("同じ階層").And.Not.Contain(needsShapes));
        }

        [Test]
        public void 正規のクリップが既にある側はその理由だけを出し名前から決まらない側の理由と分ける()
        {
            GameObject model = AddTrackShapes(_model);
            TestWorkspace.EditModel(model, root => root.Find(TestWorkspace.RightTrackPath).name = "BeltB");
            Settings settings = _workspace.CreateSettings(model);
            string root = _workspace.Folder + "/TrackClips";
            YakimaTankTrackTargetCandidate[] candidates = YakimaTankTrackClipSetup.Candidates(model);
            YakimaTankTrackClipSetup.Apply(settings, YakimaTankTrackClipSetup.Suggest(candidates, Sides.Left, null, null), null, root: root);
            Assert.That(settings.leftTrackClip != null, Is.True, "正規のクリップがない（判定にならない）");
            settings.leftTrackClip = null;
            TestWorkspace.Save(settings);
            YakimaTankTrackClipRecipe recipe = YakimaTankTrackClipRecipe.Find(settings, root);
            YakimaTankTrackClipChoice left = YakimaTankSetupWindow.TrackSelection(settings, candidates, recipe.left, Sides.Left, null);
            YakimaTankTrackClipChoice right = YakimaTankSetupWindow.TrackSelection(settings, candidates, recipe.right, Sides.Right, null);
            Assert.That(left.shape, Is.EqualTo("toward"), "左の候補がない（判定にならない）");

            string note = YakimaTankSetupWindow.TrackClipNote(settings, left, right, root);

            Assert.That(note, Does.Contain("新しく作りません").And.Contain("左の履帯の正規クリップがすでにあります").And.Contain("右の履帯は作りません"));
            Assert.That(note.Count(letter => letter == '左'), Is.EqualTo(1), "左の理由が重なる：" + note);
            Assert.That(note.Count(letter => letter == '右'), Is.EqualTo(1), "右の理由が重なる：" + note);
            Assert.That(AssetDatabase.IsValidFolder(YakimaTankTrackClipRecipe.FolderFor(settings)), Is.False, "本番の出力先に触れた");
        }

        [Test]
        public void 手順6で選ばなくても未割当の側だけ初回のクリップを作り割当済みの側は保つ()
        {
            GameObject model = AddTrackShapes(_model);
            Settings settings = _workspace.CreateSettings(model);
            AnimationClip handMade = _workspace.CreateTrackClip("HandMade", 1f,
                TestWorkspace.TrackShape(TestWorkspace.GeneratedRightTrackPath, "toward"));
            settings.rightTrackClip = handMade;
            TestWorkspace.Save(settings);
            string root = _workspace.Folder + "/TrackClips";
            (YakimaTankTrackClipChoice Left, YakimaTankTrackClipChoice Right) selections = default;
            WithWindow(settings, (window, _) => selections = window.TrackSelections());

            SetupResult result = YakimaTankTrackClipSetup.GenerateVehicle(settings, selections.Left, selections.Right, out _, root);

            Assert.That(result.Succeeded, Is.True, result.Error);
            Assert.That(AssetDatabase.GetAssetPath(settings.leftTrackClip), Is.EqualTo(YakimaTankTrackClipAssets.ClipPathFor(settings, Sides.Left, root)));
            Assert.That(settings.rightTrackClip, Is.SameAs(handMade));
        }

        [Test]
        public void 履帯で使わないを選んだ側は候補があってもその選択を使いモデルを替えると捨てて選び直す()
        {
            Settings settings = _workspace.CreateSettings(AddTrackShapes(_model));
            GameObject other = AddTrackShapes(_workspace.CreateModel("OtherTank", withEffectParts: true));
            WithWindow(settings, (window, serialized) =>
            {
                Assert.That(window.TrackSelections().Left.shape, Is.EqualTo("toward"), "候補がない（判定にならない）");

                serialized.Update();
                serialized.FindProperty("leftTrackChoice").managedReferenceValue = new YakimaTankTrackClipChoice();
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(window.TrackSelections().Left.shape, Is.Null.Or.Empty);
                Assert.That(window.TrackSelections().Right.shape, Is.EqualTo("toward"), "反対側の候補は残る");

                settings.modelPrefab = other;
                YakimaTankTrackClipChoice left = window.TrackSelections().Left;
                Assert.That(left.shape, Is.EqualTo("toward"));
                Assert.That(left.target, Is.SameAs(other.transform.Find(TestWorkspace.LeftTrackPath).GetComponent<SkinnedMeshRenderer>()));
            });
        }

        [Test]
        public void 生成の前に設定の保存と作る側の履帯クリップを示し選択と割当に合わせて変わる()
        {
            Settings settings = _workspace.CreateSettings(AddTrackShapes(_model));
            string left = System.IO.Path.GetFileName(YakimaTankTrackClipAssets.ClipPathFor(settings, Sides.Left));
            string right = System.IO.Path.GetFileName(YakimaTankTrackClipAssets.ClipPathFor(settings, Sides.Right));
            WithWindow(settings, (window, serialized) =>
            {
                window.ShowPopup();
                window.SendEvent(new Event { type = EventType.Layout });
                Assert.That(window.GenerateNote, Does.Contain("設定アセットも保存").And.Contain("未保存の変更：なし").And.Contain(left).And.Contain(right));

                Undo.RecordObject(settings, "質量");
                settings.mass += 1f;
                EditorUtility.SetDirty(settings);
                window.SendEvent(new Event { type = EventType.Layout });
                Assert.That(window.GenerateNote, Does.Contain($"未保存の変更：{YakimaTankFieldLabels.Label("mass")}）"));
                TestWorkspace.Save(settings);
                window.SendEvent(new Event { type = EventType.Layout });
                Assert.That(window.GenerateNote, Does.Contain("未保存の変更：なし"));

                settings.rightTrackClip = _workspace.CreateTrackClip("HandMade", 1f,
                    TestWorkspace.TrackShape(TestWorkspace.GeneratedRightTrackPath, "toward"));
                window.SendEvent(new Event { type = EventType.Layout });
                Assert.That(window.GenerateNote, Does.Contain(left).And.Not.Contain(right), "割当済みの側は作らない");

                serialized.Update();
                serialized.FindProperty("leftTrackChoice").managedReferenceValue = new YakimaTankTrackClipChoice();
                serialized.ApplyModifiedPropertiesWithoutUndo();
                window.SendEvent(new Event { type = EventType.Layout });
                Assert.That(window.GenerateNote, Does.Contain("新しく作りません"));

                settings.body = null;
                window.SendEvent(new Event { type = EventType.Layout });
                Assert.That(window.CanGenerate, Is.False);
                Assert.That(window.GenerateNote, Is.Null);
            });
        }

        private GameObject AddTrackShapes(GameObject model)
        {
            Mesh mesh = _workspace.CreateShapeMesh(model.name + "TrackMesh", "toward");
            return TestWorkspace.EditModel(model, root =>
            {
                root.Find(TestWorkspace.LeftTrackPath).GetComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
                root.Find(TestWorkspace.RightTrackPath).GetComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
            });
        }

        /// <summary>設定を選んだウィンドウを使う。use が出さなければ、表示も描画もしない。</summary>
        private static void WithWindow(Settings settings, Action<YakimaTankSetupWindow, SerializedObject> use)
        {
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                var serialized = new SerializedObject(window);
                serialized.FindProperty("settings").objectReferenceValue = settings;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                use(window, serialized);
            }
            finally
            {
                if (window != null)
                {
                    Object.DestroyImmediate(window);
                }
            }
        }

        private Settings NewSettings()
        {
            var settings = ScriptableObject.CreateInstance<Settings>();
            AssetDatabase.CreateAsset(settings, _workspace.Folder + "/New.asset");
            return settings;
        }

        private static int Changed(Settings settings, YakimaTankSetupStep step)
        {
            return YakimaTankSettingsDefaults.ChangedCount(new SerializedObject(settings), step);
        }
    }
}
