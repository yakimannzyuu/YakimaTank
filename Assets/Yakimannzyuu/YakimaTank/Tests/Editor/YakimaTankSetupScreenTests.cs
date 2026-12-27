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
            var serialized = new SerializedObject(settings);
            SerializedProperty turrets = serialized.FindProperty(nameof(Settings.turrets));

            YakimaTankSetupWindow.SetFirstTurret(turrets, nameof(YakimaTankTurretEntry.turret), null);
            Assert.That(turrets.arraySize, Is.EqualTo(0));

            YakimaTankSetupWindow.SetFirstTurret(turrets, nameof(YakimaTankTurretEntry.turret), turret);
            YakimaTankSetupWindow.SetFirstTurret(turrets, nameof(YakimaTankTurretEntry.barrel), barrel);
            serialized.ApplyModifiedProperties();
            Assert.That(settings.turrets, Has.Length.EqualTo(1));
            Assert.That(settings.turrets[0].turret, Is.SameAs(turret));
            Assert.That(settings.turrets[0].barrel, Is.SameAs(barrel));
            Assert.That(settings.turrets[0].muzzle == null, Is.True);

            settings.turrets = new[]
            {
                new YakimaTankTurretEntry { turret = turret, barrel = barrel, muzzle = barrel },
                new YakimaTankTurretEntry { turret = hull, barrel = turret }
            };
            serialized.Update();
            YakimaTankSetupWindow.SetFirstTurret(turrets, nameof(YakimaTankTurretEntry.barrel), hull);
            serialized.ApplyModifiedProperties();
            Assert.That(settings.turrets, Has.Length.EqualTo(2));
            Assert.That(settings.turrets[0].turret, Is.SameAs(turret));
            Assert.That(settings.turrets[0].barrel, Is.SameAs(hull));
            Assert.That(settings.turrets[0].muzzle, Is.SameAs(barrel));
            Assert.That(settings.turrets[1].turret, Is.SameAs(hull));
            Assert.That(settings.turrets[1].barrel, Is.SameAs(turret));
        }

        [Test]
        public void 輪の一覧は空の行を足し真ん中の行を外してもほかの行の順番を保つ()
        {
            Settings settings = _workspace.CreateSettings(_model);
            Transform[] wheels = settings.leftWheels.ToArray();
            var serialized = new SerializedObject(settings);
            SerializedProperty list = serialized.FindProperty(nameof(Settings.leftWheels));

            Assert.That(YakimaTankSetupWindow.ReferenceName(list.GetArrayElementAtIndex(1)), Is.EqualTo("leftWheels[1]"));
            YakimaTankSetupWindow.AddElement(list);
            YakimaTankSetupWindow.RemoveElement(list, 1);
            serialized.ApplyModifiedProperties();

            Assert.That(settings.leftWheels, Has.Length.EqualTo(3));
            Assert.That(settings.leftWheels[0], Is.SameAs(wheels[0]));
            Assert.That(settings.leftWheels[1], Is.SameAs(wheels[2]));
            Assert.That(settings.leftWheels[2] == null, Is.True);
        }

        [TestCase(479f, true)]
        [TestCase(480f, false)]
        public void 幅が480未満なら手順をポップアップに畳む(float width, bool narrow)
        {
            Assert.That(YakimaTankSetupWindow.IsNarrow(width), Is.EqualTo(narrow));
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

        private GameObject AddTrackShapes(GameObject model)
        {
            Mesh mesh = _workspace.CreateShapeMesh(model.name + "TrackMesh", "toward");
            return TestWorkspace.EditModel(model, root =>
            {
                root.Find(TestWorkspace.LeftTrackPath).GetComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
                root.Find(TestWorkspace.RightTrackPath).GetComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
            });
        }

        /// <summary>設定を選んだウィンドウを、表示せずに使う（描画はしない）。</summary>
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
                Object.DestroyImmediate(window);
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
