using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    public class YakimaTankSettingsTests
    {
        private TestWorkspace _workspace;
        private GameObject _model;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _model = _workspace.CreateModel();
        }

        [TearDown]
        public void TearDown()
        {
            YakimaTankSetupValidator.LayerLookupForTests = null;
            _workspace.Dispose();
        }

        [Test]
        public void 再適用できる値は設定と受けるUdonに同じ名前と型である()
        {
            foreach (var group in YakimaTankRuntimeValues.Groups)
            {
                foreach (string name in group.Value)
                {
                    Assert.That(YakimaTankRuntimeValues.SettingsField(name), Is.Not.Null, "設定に " + name + " がない");
                    Assert.That(YakimaTankRuntimeValues.BehaviourField(group.Key, name), Is.Not.Null, group.Key.Name + " に " + name + " がない");
                    Assert.That(YakimaTankRuntimeValues.SettingsField(name).FieldType, Is.EqualTo(YakimaTankRuntimeValues.BehaviourField(group.Key, name).FieldType), name);
                }
            }
        }

        [Test]
        public void 走行の演出の再適用できる値はSPECの13項目で演出のUdonが受ける()
        {
            Assert.That(YakimaTankRuntimeValues.EffectsNames, Is.EquivalentTo(new[]
            {
                "animateRoadWheels", "leftWheelAxis", "rightWheelAxis", "invertLeftWheels", "invertRightWheels",
                "engineFullLoadSpeed", "engineIdlePitch", "engineFullPitch", "engineIdleVolume", "engineFullVolume", "engineResponseSeconds",
                "leftTrackCycleMeters", "rightTrackCycleMeters"
            }));
            Assert.That(YakimaTankRuntimeValues.NamesFor(typeof(YakimaTankVehicleEffects)), Is.EquivalentTo(YakimaTankRuntimeValues.EffectsNames));
            Assert.That(YakimaTankRuntimeValues.Receivers, Does.Contain(typeof(YakimaTankVehicleEffects)), "Play 中の再適用が演出の Udon にも書く");
        }

        [Test]
        public void VRの調整値の初期値は仕様の仮の値()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            Assert.That(settings.gripThreshold, Is.EqualTo(0.5f));
            Assert.That(settings.maxTwistAngle, Is.EqualTo(45f));
            Assert.That(settings.maxPushDistance, Is.EqualTo(0.15f));
            Assert.That(settings.reverseThreshold, Is.EqualTo(0.5f));
            Assert.That(settings.deadzone, Is.EqualTo(0.1f));
            Assert.That(settings.seatOffset, Is.EqualTo(Vector3.zero));
        }

        [TestCase(1)]
        [TestCase(6)]
        [TestCase(7)]
        [TestCase(9)]
        public void 版8でない設定は読み込んでも版を変えずErrorになりファイルも書き換えない(int version)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model, "Unsupported" + version);
            string path = TestWorkspace.Save(settings);
            TestWorkspace.RewriteAsVersion(path, version);
            string before = System.IO.File.ReadAllText(path);

            YakimaTankSetupSettingsV0_8 reloaded = TestWorkspace.Reload(settings);

            Assert.That(reloaded.schemaVersion, Is.EqualTo(version), "読み込みで版を進めた");
            Assert.That(YakimaTankSetupValidator.Validate(reloaded).Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(reloaded.schemaVersion)), Is.True);
            Assert.That(System.IO.File.ReadAllText(path), Is.EqualTo(before), "読み込みだけでファイルを書き換えた");
        }

        [Test]
        public void 旧設定は読み込んでも版と値と古い砲塔の参照を変えずファイルも書き換えない()
        {
            var legacy = ScriptableObject.CreateInstance<YakimaTankSetupSettings>();
            legacy.schemaVersion = 6;
            legacy.mass = 1234f;
            legacy.turret = _model.transform.Find(TestWorkspace.TurretPath);
            legacy.barrel = _model.transform.Find(TestWorkspace.BarrelPath);
            string path = _workspace.Folder + "/LegacySettings.asset";
            AssetDatabase.CreateAsset(legacy, path);
            AssetDatabase.SaveAssetIfDirty(legacy);
            string before = System.IO.File.ReadAllText(path);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var reloaded = AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettings>(path);

            Assert.That(reloaded.schemaVersion, Is.EqualTo(6), "読み込みで版を進めた");
            Assert.That(reloaded.mass, Is.EqualTo(1234f));
            Assert.That(reloaded.turret, Is.SameAs(_model.transform.Find(TestWorkspace.TurretPath)), "古い砲塔の参照を移した・消した");
            Assert.That(reloaded.barrel, Is.SameAs(_model.transform.Find(TestWorkspace.BarrelPath)));
            Assert.That(reloaded.turrets, Is.Empty, "読み込みで砲塔のリストへ移した");
            Assert.That(System.IO.File.ReadAllText(path), Is.EqualTo(before), "読み込みだけでファイルを書き換えた");
        }

        [Test]
        public void 版8の項目は旧型から移行専用の2項目を除いたものと一致し既定値も同じ()
        {
            var legacy = ScriptableObject.CreateInstance<YakimaTankSetupSettings>();
            var current = ScriptableObject.CreateInstance<YakimaTankSetupSettingsV0_8>();
            try
            {
                Assert.That(current.schemaVersion, Is.EqualTo(8));
                // 移行専用の turret・barrel は internal の SerializeField なので、非 public も含めて
                // 宣言されたインスタンス項目だけを数える（既定の GetFields は public のみで、
                // 定数 CurrentSchemaVersion まで拾う）。
                const System.Reflection.BindingFlags itemFlags =
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly;
                var legacyFields = typeof(YakimaTankSetupSettings).GetFields(itemFlags).ToDictionary(f => f.Name);
                var currentFields = typeof(YakimaTankSetupSettingsV0_8).GetFields(itemFlags).ToDictionary(f => f.Name);
                Assert.That(legacyFields.Keys.Except(currentFields.Keys), Is.EquivalentTo(new[] { "turret", "barrel" }));
                Assert.That(currentFields.Keys.Except(legacyFields.Keys), Is.Empty);
                foreach (string name in currentFields.Keys.Where(name => name != nameof(current.schemaVersion)))
                {
                    object expected = legacyFields[name].GetValue(legacy);
                    object actual = currentFields[name].GetValue(current);
                    if (expected is System.Array expectedArray)
                    {
                        Assert.That(actual, Is.EqualTo(expectedArray), name);
                    }
                    else
                    {
                        Assert.That(actual, Is.EqualTo(expected), name);
                    }
                }
            }
            finally
            {
                Object.DestroyImmediate(legacy);
                Object.DestroyImmediate(current);
            }
        }

        [Test]
        public void 版ごとに足した項目の表は今の版まであり版8は項目を足さず旧型との差は移行専用の2項目だけ()
        {
            Assert.That(TestWorkspace.AddedInVersion, Has.Length.EqualTo(YakimaTankSetupSettingsV0_8.CurrentSchemaVersion + 1), "版を上げたら、足した項目を表に足す");
            Assert.That(TestWorkspace.AddedEffectsInVersion7.Distinct().Count(), Is.EqualTo(25));
            Assert.That(TestWorkspace.AddedStructureInVersion7.Distinct().Count(), Is.EqualTo(4));
            foreach (string name in TestWorkspace.AddedInVersion.SelectMany(names => names))
            {
                Assert.That(typeof(YakimaTankSetupSettingsV0_8).GetField(name), Is.Not.Null, name + " が設定の公開の項目にない");
            }
        }

        [Test]
        public void HPと復活の調整値の初期値は仕様の仮の値()
        {
            var settings = ScriptableObject.CreateInstance<YakimaTankSetupSettingsV0_8>();
            try
            {
                Assert.That(settings.maxHealth, Is.EqualTo(100f));
                Assert.That(settings.damage, Is.EqualTo(25f), "4 発で破壊");
                Assert.That(settings.respawnDelay, Is.EqualTo(5f));
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        [TestCase(nameof(YakimaTankSetupSettingsV0_8.maxHealth), 0.99f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.maxHealth), float.NaN)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.damage), -0.01f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.damage), float.PositiveInfinity)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.respawnDelay), -0.01f)]
        public void HPと復活の調整値が範囲外ならErrorになる(string field, float value)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            typeof(YakimaTankSetupSettingsV0_8).GetField(field).SetValue(settings, value);
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == field), Is.True);
        }

        [Test]
        public void HPと復活の調整値は範囲の端なら通る()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.maxHealth = 1f;
            settings.damage = 0f;
            settings.respawnDelay = 0f;
            Assert.That(YakimaTankSetupValidator.Validate(settings).Where(d => d.Severity == SetupSeverity.Error), Is.Empty);
        }

        [Test]
        public void 砲塔と武器の調整値の初期値は仕様の仮の値()
        {
            var settings = ScriptableObject.CreateInstance<YakimaTankSetupSettingsV0_8>();
            try
            {
                Assert.That(settings.turretTurnRate, Is.EqualTo(30f));
                Assert.That(settings.gunTurnRate, Is.EqualTo(15f));
                Assert.That(settings.gunPitchMin, Is.EqualTo(-10f));
                Assert.That(settings.gunPitchMax, Is.EqualTo(20f));
                Assert.That(settings.shellSpeed, Is.EqualTo(200f));
                Assert.That(settings.shellGravity, Is.EqualTo(9.81f));
                Assert.That(settings.shellLifetime, Is.EqualTo(3f));
                Assert.That(settings.reloadTime, Is.EqualTo(3f));
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        [TestCase(nameof(YakimaTankSetupSettingsV0_8.turretTurnRate), 0f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.gunTurnRate), -1f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.gunPitchMin), 1f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.gunPitchMin), -91f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.gunPitchMax), -1f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.gunPitchMax), 91f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.shellSpeed), 0f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.shellGravity), -0.01f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.shellLifetime), 0f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.reloadTime), float.NaN)]
        public void 砲塔と武器の調整値が範囲外ならErrorになる(string field, float value)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            typeof(YakimaTankSetupSettingsV0_8).GetField(field).SetValue(settings, value);
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == field), Is.True);
        }

        [Test]
        public void 装填の時間が同期の送る間隔以下ならErrorになる()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.sendInterval = 0.5f;
            settings.reloadTime = 0.5f;
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(settings.reloadTime)), Is.True);

            settings.reloadTime = 0.51f;
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Field == nameof(settings.reloadTime)), Is.False);
        }

        [Test]
        public void 砲身の下にメッシュも砲口の印もなければErrorになり砲口の印があれば通る()
        {
            GameObject rigged = _workspace.CreateRiggedModel();
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateRiggedSettings(rigged);
            Assert.That(YakimaTankSetupValidator.HasErrors(YakimaTankSetupValidator.Validate(settings)), Is.False, "砲口の印がある");

            string path = AssetDatabase.GetAssetPath(rigged);
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            Object.DestroyImmediate(contents.transform.Find("Armature/TurretPivot/GunPivot/MuzzlePosition").gameObject);
            PrefabUtility.SaveAsPrefabAsset(contents, path);
            PrefabUtility.UnloadPrefabContents(contents);

            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == YakimaTankSetupValidator.BarrelField), Is.True);
        }

        [Test]
        public void メッシュも砲口の印もない砲身でも有効な砲口を指定していれば通る()
        {
            GameObject rigged = TestWorkspace.EditModel(_workspace.CreateRiggedModel(), root => root.Find("Armature/TurretPivot/GunPivot/MuzzlePosition").name = "Tip");
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateRiggedSettings(rigged);
            Assert.That(ErrorFields(settings), Is.EqualTo(new[] { YakimaTankSetupValidator.BarrelField }), "指定も印もメッシュもない");

            settings.FirstTurret.muzzle = rigged.transform.Find("Armature/TurretPivot/GunPivot/Tip");

            Assert.That(ErrorFields(settings), Is.Empty);
        }

        [TestCase("砲身の外")]
        [TestCase("砲身そのもの")]
        [TestCase("旧モデル")]
        [TestCase("消えた部位")]
        public void 使えない砲口の指定は代わりの位置があっても砲口のErrorになる(string invalid)
        {
            GameObject other = _workspace.CreateModel("OtherTank");
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            Assert.That(ErrorFields(settings), Is.Empty, "未指定なら砲身のメッシュの前の端で通る");
            switch (invalid)
            {
                case "砲身の外":
                    settings.FirstTurret.muzzle = settings.FirstTurret.turret;
                    break;
                case "砲身そのもの":
                    settings.FirstTurret.muzzle = settings.FirstTurret.barrel;
                    break;
                case "旧モデル":
                    settings.FirstTurret.muzzle = other.transform.Find(TestWorkspace.BarrelPath);
                    break;
                default:
                    _model = TestWorkspace.EditModel(_model, root => new GameObject("Tip").transform.SetParent(root.Find(TestWorkspace.BarrelPath), false));
                    settings.FirstTurret.muzzle = _model.transform.Find(TestWorkspace.BarrelPath + "/Tip");
                    Assert.That(ErrorFields(settings), Is.Empty, "消す前は使える");
                    TestWorkspace.EditModel(_model, root => Object.DestroyImmediate(root.Find(TestWorkspace.BarrelPath + "/Tip").gameObject));
                    TestWorkspace.Save(settings);
                    settings = TestWorkspace.Reload(settings);
                    break;
            }

            Assert.That(ErrorFields(settings), Is.EqualTo(new[] { YakimaTankSetupValidator.MuzzleField }));
            Assert.That(YakimaTankMuzzle.Fixes(settings).Any(), Is.EqualTo(invalid == "砲身の外" || invalid == "砲身そのもの"), "直し方は、砲身の下にないときだけ出す");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void 砲身の兄弟の砲口は共通の親を砲身にするか砲口を外すと直り見るだけでは書かずUndo1回で戻る(bool parent)
        {
            YakimaTankSetupSettingsV0_8 settings = SiblingMuzzleSettings();
            Transform gun = _model.transform.Find(TestWorkspace.GunPath);
            string before = EditorJsonUtility.ToJson(settings);
            YakimaTankSetupSettingsV0_8 copy = Object.Instantiate(settings);
            copy.name = settings.name;
            if (parent)
            {
                copy.FirstTurret.barrel = gun;
            }
            else
            {
                copy.FirstTurret.muzzle = null;
            }

            string expected = EditorJsonUtility.ToJson(copy);
            Object.DestroyImmediate(copy);
            Assert.That(ErrorFields(settings), Is.EqualTo(new[] { YakimaTankSetupValidator.MuzzleField }), "前提");

            var fixes = YakimaTankMuzzle.Fixes(settings);

            Assert.That(fixes.Select(fix => (fix.Field, fix.Part, fix.Problem)), Is.EqualTo(new[]
            {
                (YakimaTankSetupValidator.BarrelField, gun, (string)null),
                (YakimaTankSetupValidator.MuzzleField, null, null)
            }));
            Assert.That(fixes[0].Effect, Does.Contain(TestWorkspace.GunPath));
            Assert.That(fixes[1].Effect, Does.Contain("メッシュの前の端"));
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before), "見るだけでは書かない");

            Assert.That(YakimaTankMuzzle.Apply(settings, fixes[parent ? 0 : 1]), Is.Null);

            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(expected), "その 1 欄だけが変わる");
            Assert.That(ErrorFields(settings), Is.Empty);
            Assert.That(YakimaTankMuzzle.Fixes(settings), Is.Empty);

            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
        }

        [TestCase("砲塔そのもの", "砲塔そのもの")]
        [TestCase("砲塔の外", "砲塔の下にない")]
        [TestCase("砲塔が空", "砲塔を選んで")]
        [TestCase("砲身そのもの", "砲身を含む部位")]
        [TestCase("砲身の親", "砲身を含む部位")]
        [TestCase("モデルのルート", "砲身を含む部位")]
        public void 共通の親を砲身にできなければ理由を示し反映しても書かず砲口を外す直し方は残る(string kind, string reason)
        {
            YakimaTankSetupSettingsV0_8 settings = SiblingMuzzleSettings();
            switch (kind)
            {
                case "砲塔そのもの":
                    _model = TestWorkspace.EditModel(_model, root => root.Find(TestWorkspace.GunPath + "/Tip").SetParent(root.Find(TestWorkspace.TurretPath), false));
                    break;
                case "砲塔の外":
                    settings.FirstTurret.muzzle = _model.transform.Find("Left");
                    break;
                case "砲塔が空":
                    settings.FirstTurret.turret = null;
                    break;
                case "砲身そのもの":
                    settings.FirstTurret.muzzle = settings.FirstTurret.barrel;
                    break;
                case "砲身の親":
                    settings.FirstTurret.muzzle = _model.transform.Find(TestWorkspace.GunPath);
                    break;
                default:
                    settings.FirstTurret.muzzle = _model.transform;
                    break;
            }

            string before = EditorJsonUtility.ToJson(settings);
            var fixes = YakimaTankMuzzle.Fixes(settings);

            Assert.That(fixes.Select(fix => fix.Problem == null), Is.EqualTo(new[] { false, true }));
            Assert.That(fixes[0].Problem, Does.Contain(reason));
            Assert.That(YakimaTankMuzzle.Apply(settings, fixes[0]), Is.Not.Null);
            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void 砲口を外す直し方は砲身の下の印があればそれを使うと示し印もメッシュもなければ理由を示す(bool marker)
        {
            GameObject rigged = TestWorkspace.EditModel(_workspace.CreateRiggedModel(), root =>
            {
                Transform pivot = root.Find("Armature/TurretPivot");
                if (!marker)
                {
                    root.Find("Armature/TurretPivot/GunPivot/MuzzlePosition").name = "Other";
                }

                new GameObject("Tip").transform.SetParent(pivot, false);
            });
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateRiggedSettings(rigged);
            settings.FirstTurret.muzzle = rigged.transform.Find("Armature/TurretPivot/Tip");

            YakimaTankMuzzleFix clear = YakimaTankMuzzle.Fixes(settings).Single(fix => fix.Field == YakimaTankSetupValidator.MuzzleField);

            Assert.That(clear.Problem == null, Is.EqualTo(marker));
            Assert.That(marker ? clear.Effect : clear.Problem, Does.Contain(marker ? "名前に Muzzle を含む部位" : "位置を決められません"));
            Assert.That(YakimaTankMuzzle.Apply(settings, clear) == null, Is.EqualTo(marker));
            Assert.That(ErrorFields(settings), Is.EqualTo(marker ? new string[0] : new[] { YakimaTankSetupValidator.MuzzleField }));
        }

        [Test]
        public void 見せた後に設定が変わった直し方は反映せず理由を返す()
        {
            YakimaTankSetupSettingsV0_8 settings = SiblingMuzzleSettings();
            var shown = YakimaTankMuzzle.Fixes(settings);
            Assert.That(shown.Count, Is.EqualTo(2), "前提");
            settings.FirstTurret.turret = _model.transform.Find(TestWorkspace.GunPath);
            string before = EditorJsonUtility.ToJson(settings);

            Assert.That(YakimaTankMuzzle.Apply(settings, shown[0]), Does.Contain("変わりました"));

            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(before));
        }

        [Test]
        public void 砲身が今のモデルの外なら砲身を選び直すのが先なので砲口の直し方を出さない()
        {
            YakimaTankSetupSettingsV0_8 settings = SiblingMuzzleSettings();
            Assert.That(YakimaTankMuzzle.Fixes(settings), Is.Not.Empty, "前提");
            settings.FirstTurret.barrel = _workspace.CreateModel("OtherTank").transform.Find(TestWorkspace.BarrelPath);

            Assert.That(YakimaTankMuzzle.Fixes(settings), Is.Empty);
        }

        private YakimaTankSetupSettingsV0_8 SiblingMuzzleSettings()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            _model = TestWorkspace.AddSiblingMuzzle(_model);
            settings.FirstTurret.muzzle = _model.transform.Find(TestWorkspace.GunPath + "/Tip");
            return settings;
        }

        private static string[] ErrorFields(YakimaTankSetupSettingsV0_8 settings)
        {
            return YakimaTankSetupValidator.Validate(settings).Where(d => d.Severity == SetupSeverity.Error).Select(d => d.Field).ToArray();
        }

        [Test]
        public void 砲身が砲塔の下になければErrorになる()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.FirstTurret.barrel = _model.transform.Find("Hull");
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == YakimaTankSetupValidator.BarrelField), Is.True);

            settings.FirstTurret.barrel = settings.FirstTurret.turret;
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == YakimaTankSetupValidator.BarrelField), Is.True, "砲塔そのもの");
        }

        [Test]
        public void 接触の調整値の初期値は仕様の仮の値()
        {
            var settings = ScriptableObject.CreateInstance<YakimaTankSetupSettingsV0_8>();
            try
            {
                Assert.That(settings.contactStopRate, Is.EqualTo(10f));
                Assert.That(settings.contactPushStrength, Is.EqualTo(20f));
                Assert.That(settings.contactMaxPushAcceleration, Is.EqualTo(5f));
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        [TestCase(nameof(YakimaTankSetupSettingsV0_8.contactStopRate), -0.01f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.contactPushStrength), -0.01f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.contactMaxPushAcceleration), -0.01f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.contactStopRate), float.NaN)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.contactMaxPushAcceleration), float.PositiveInfinity)]
        public void 接触の調整値が負か数でなければErrorになる(string field, float value)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            typeof(YakimaTankSetupSettingsV0_8).GetField(field).SetValue(settings, value);
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == field), Is.True);
        }

        [Test]
        public void 接触の調整値は0なら通る()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.contactStopRate = 0f;
            settings.contactPushStrength = 0f;
            settings.contactMaxPushAcceleration = 0f;
            Assert.That(YakimaTankSetupValidator.HasErrors(YakimaTankSetupValidator.Validate(settings)), Is.False);
        }

        [Test]
        public void 同期の調整値の初期値は仕様の仮の値()
        {
            var settings = ScriptableObject.CreateInstance<YakimaTankSetupSettingsV0_8>();
            try
            {
                Assert.That(settings.sendInterval, Is.EqualTo(0.1f));
                Assert.That(settings.maxExtrapolation, Is.EqualTo(0.25f));
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        [TestCase(nameof(YakimaTankSetupSettingsV0_8.sendInterval), 0.04f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.sendInterval), 1.01f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.maxExtrapolation), -0.01f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.maxExtrapolation), 1.01f)]
        public void 同期の調整値が範囲外ならErrorになる(string field, float value)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            typeof(YakimaTankSetupSettingsV0_8).GetField(field).SetValue(settings, value);
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == field), Is.True);
        }

        [Test]
        public void この版より新しい設定の版はErrorになる()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.schemaVersion = YakimaTankSetupSettingsV0_8.CurrentSchemaVersion + 1;
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(settings.schemaVersion)), Is.True);
        }

        [Test]
        public void Walkthroughのレイヤーがなければ生成の前にErrorになる()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            YakimaTankSetupValidator.LayerLookupForTests = name => -1;

            var diagnostics = YakimaTankSetupValidator.Validate(settings);

            Assert.That(diagnostics.Any(d => d.Severity == SetupSeverity.Error && d.Message.Contains(YakimaTankSetupValidator.WalkthroughLayer)), Is.True);
        }

        [Test]
        public void 元のモデルのトリガーでないコライダーは無効にするものを一覧にしたWarningになる()
        {
            GameObject withColliders = _workspace.CreateModel("ColliderTank", withColliders: true);
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(withColliders, "ColliderSettings");

            var diagnostics = YakimaTankSetupValidator.Validate(settings);

            Assert.That(YakimaTankSetupValidator.HasErrors(diagnostics), Is.False);
            SetupDiagnostic warning = diagnostics.Single(d => d.Severity == SetupSeverity.Warning && d.Field == nameof(settings.modelPrefab));
            StringAssert.Contains("Hull の BoxCollider", warning.Message);
            StringAssert.DoesNotContain("SphereCollider", warning.Message, "トリガーのコライダーは無効にしない");
        }

        [TestCase(nameof(YakimaTankSetupSettingsV0_8.gripThreshold), 0f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.gripThreshold), 1.5f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.maxTwistAngle), 0f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.maxPushDistance), 0f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.reverseThreshold), 1f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.deadzone), -0.1f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.deadzone), 1f)]
        public void VRの調整値が範囲外ならErrorになる(string field, float value)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            typeof(YakimaTankSetupSettingsV0_8).GetField(field).SetValue(settings, value);
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == field), Is.True);
        }

        [Test]
        public void 同じ名前が並ぶ階層は番号つきのパスになる()
        {
            Transform wheel = _model.transform.Find("Left").GetChild(1);
            Assert.That(YakimaTankModelPaths.GetPath(wheel, _model.transform), Is.EqualTo("Left/Wheel[1]"));
            Assert.That(YakimaTankModelPaths.GetPath(_model.transform.Find("Hull"), _model.transform), Is.EqualTo("Hull"));
        }

        [Test]
        public void 番号つきのパスは同じTransformに戻る()
        {
            Transform wheel = _model.transform.Find("Right").GetChild(2);
            string path = YakimaTankModelPaths.GetPath(wheel, _model.transform);
            Assert.That(YakimaTankModelPaths.TryResolve(_model.transform, path, out Transform resolved, out _), Is.True);
            Assert.That(resolved, Is.SameAs(wheel));
        }

        [TestCase("Wheel[0]")]
        [TestCase("Left/Wheel")]
        [TestCase(@"Back\Slash")]
        [TestCase("]Wheel[")]
        public void 名前に予約文字があってもパスは同じTransformに戻る(string name)
        {
            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                Transform Node(string nodeName, Transform parent)
                {
                    Transform node = ObjectFactory.CreateGameObject(preview, HideFlags.None, nodeName).transform;
                    node.SetParent(parent, false);
                    return node;
                }

                Transform root = Node("Root", null);
                Node("Wheel", root);
                Node("Left", root);
                Node("Child", Node(name, root));
                Transform duplicates = Node("Duplicates", root);
                Node(name, duplicates);
                Node(name, duplicates);

                foreach (Transform node in root.GetComponentsInChildren<Transform>(true).Where(t => t != root))
                {
                    string path = YakimaTankModelPaths.GetPath(node, root);
                    Assert.That(YakimaTankModelPaths.TryResolve(root, path, out Transform resolved, out string error), Is.True, path + ": " + error);
                    Assert.That(resolved, Is.SameAs(node), path);
                }
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        [Test]
        public void 名前だけで曖昧なパスは解決せずに候補を返す()
        {
            Assert.That(YakimaTankModelPaths.TryResolve(_model.transform, "Left/Wheel", out Transform resolved, out string error), Is.False);
            Assert.That(resolved, Is.Null);
            StringAssert.Contains("Wheel[0]", error);
        }

        [Test]
        public void ないパスは解決せずに子の一覧を返す()
        {
            Assert.That(YakimaTankModelPaths.TryResolve(_model.transform, "Hull/Gun", out _, out string error), Is.False);
            StringAssert.Contains("Turret", error);
        }

        [Test]
        public void 対応を全部埋めた設定は検証を通る()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            Assert.That(YakimaTankSetupValidator.Validate(settings), Is.Empty);
        }

        [Test]
        public void 車体と転輪がない設定は生成の前にErrorになる()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.body = null;
            settings.leftWheels = new Transform[0];
            var errors = YakimaTankSetupValidator.Validate(settings).Where(d => d.Severity == SetupSeverity.Error).Select(d => d.Field).ToList();
            Assert.That(errors, Does.Contain(nameof(YakimaTankSetupSettingsV0_8.body)));
            Assert.That(errors, Does.Contain(nameof(YakimaTankSetupSettingsV0_8.leftWheels)));
        }

        [Test]
        public void 元のモデルの外を指す対応はErrorになる()
        {
            GameObject other = _workspace.CreateModel("OtherTank");
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.body = other.transform.Find("Hull");
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(settings.body)), Is.True);
        }

        [Test]
        public void 同じ転輪が左右に重なるとErrorになる()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.rightWheels = settings.rightWheels.Take(2).Concat(new[] { settings.leftWheels[0] }).ToArray();
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Message.Contains("左右の両方")), Is.True);
        }

        [Test]
        public void 転輪が親子で重なると側をまたいでもErrorになり重なる輪の行をすべて示す()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            Transform parent = _model.transform.Find("Left");
            settings.rightWheels = settings.rightWheels.Concat(new[] { parent }).ToArray();

            SetupDiagnostic[] errors = YakimaTankSetupValidator.Validate(settings).Where(d => d.Severity == SetupSeverity.Error).ToArray();

            Assert.That(errors, Has.Length.EqualTo(1));
            Assert.That(errors[0].Field, Is.EqualTo(nameof(settings.rightWheels)));
            Assert.That(errors[0].Message, Does.Contain("親子").And.Contain("Left/Wheel[0]"));
            Assert.That(errors[0].Places.Select(place => place.Field), Is.EqualTo(new[] { "rightWheels[3]", "leftWheels[0]", "leftWheels[1]", "leftWheels[2]" }));
        }

        [Test]
        public void 回すだけの輪が親子で重なっても今まで生成できた設定なので止めない()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.leftExtraWheels = new[] { _model.transform.Find("Left"), settings.leftWheels[0] };

            Assert.That(YakimaTankSetupValidator.HasErrors(YakimaTankSetupValidator.Validate(settings)), Is.False);
        }

        [Test]
        public void 輪に車体か砲塔か砲身かその祖先を指定するとその輪の項目がErrorになる(
            [Values(nameof(YakimaTankSetupSettingsV0_8.leftWheels), nameof(YakimaTankSetupSettingsV0_8.rightWheels),
                nameof(YakimaTankSetupSettingsV0_8.leftExtraWheels), nameof(YakimaTankSetupSettingsV0_8.rightExtraWheels))] string field,
            [Values("", "Hull", TestWorkspace.TurretPath, TestWorkspace.BarrelPath)] string path)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            Transform part = path == "" ? _model.transform : _model.transform.Find(path);
            Assert.That(part != null, Is.True, "指定する階層がない（判定にならない）");
            System.Reflection.FieldInfo wheels = typeof(YakimaTankSetupSettingsV0_8).GetField(field);
            wheels.SetValue(settings, ((Transform[])wheels.GetValue(settings) ?? new Transform[0]).Concat(new[] { part }).ToArray());

            Assert.That(YakimaTankSetupValidator.Validate(settings)
                .Any(d => d.Severity == SetupSeverity.Error && d.Field == field && d.Message.Contains("を含む階層")), Is.True);
        }

        [Test]
        public void 輪が砲塔の子孫でもゲーム用の階層を動かさないので止めない()
        {
            string path = AssetDatabase.GetAssetPath(_model);
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            new GameObject("Roller").transform.SetParent(contents.transform.Find(TestWorkspace.TurretPath), false);
            PrefabUtility.SaveAsPrefabAsset(contents, path);
            PrefabUtility.UnloadPrefabContents(contents);
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.leftExtraWheels = new[] { _model.transform.Find(TestWorkspace.TurretPath + "/Roller"), null };
            Assert.That(settings.leftExtraWheels[0] != null, Is.True, "輪を選べていない（判定にならない）");

            Assert.That(YakimaTankSetupValidator.HasErrors(YakimaTankSetupValidator.Validate(settings)), Is.False);
        }

        [TestCase(nameof(YakimaTankSetupSettingsV0_8.mass), 0f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.driveTorque), -1f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.suspensionDistance), 0f)]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.brakeTorque), float.NaN)]
        public void 範囲外の値はErrorになる(string field, float value)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            typeof(YakimaTankSetupSettingsV0_8).GetField(field).SetValue(settings, value);
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == field), Is.True);
        }

        [TestCase("Packages/com.example/Vehicle.prefab")]
        [TestCase("Assets/Vehicle.asset")]
        [TestCase("")]
        public void 出力先がAssetsの下のprefabでなければErrorになる(string path)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.outputPrefabPath = path;
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(settings.outputPrefabPath)), Is.True);
        }

        [Test]
        public void 半径を自動にした転輪にメッシュがなければErrorになり半径を決めれば通る()
        {
            string path = AssetDatabase.GetAssetPath(_model);
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            new GameObject("Empty").transform.SetParent(contents.transform.Find("Left"), false);
            PrefabUtility.SaveAsPrefabAsset(contents, path);
            PrefabUtility.UnloadPrefabContents(contents);
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            Assert.That(settings.leftWheels.Any(w => w.name == "Empty"), Is.True, "メッシュのない転輪を選べていない（判定にならない）");

            settings.wheelRadius = 0f;
            Assert.That(YakimaTankSetupValidator.Validate(settings)
                .Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(settings.wheelRadius)), Is.True);

            settings.wheelRadius = TestWorkspace.WheelRadius;
            Assert.That(YakimaTankSetupValidator.Validate(settings)
                .Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(settings.wheelRadius)), Is.False);
        }

        [Test]
        public void メッシュのない転輪が左右に何個あっても半径のErrorは1件で対象をすべて示し半径を1回決めれば消える()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateBoneWheelSettings(_workspace.CreateBoneWheelModel());

            SetupDiagnostic error = YakimaTankSetupValidator.Validate(settings).Single();

            Assert.That(error.Severity, Is.EqualTo(SetupSeverity.Error));
            Assert.That(error.Field, Is.EqualTo(nameof(settings.wheelRadius)));
            Assert.That(error.Message, Does.Contain("6 個").And.Contain("左 3 個").And.Contain("右 3 個"));
            foreach (Transform wheel in settings.leftWheels.Concat(settings.rightWheels))
            {
                Assert.That(error.Message, Does.Contain(YakimaTankModelPaths.GetPath(wheel, settings.modelPrefab.transform)));
            }

            settings.wheelRadius = TestWorkspace.WheelRadius;
            Assert.That(YakimaTankSetupValidator.Validate(settings), Is.Empty);
        }

        [Test]
        public void 左右の転輪の数が違えばWarningになるが生成は止めない()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.rightWheels = settings.rightWheels.Take(2).ToArray();

            var diagnostics = YakimaTankSetupValidator.Validate(settings);

            Assert.That(YakimaTankSetupValidator.HasErrors(diagnostics), Is.False);
            Assert.That(diagnostics.Any(d => d.Severity == SetupSeverity.Warning && d.Field == nameof(settings.rightWheels)), Is.True);
        }

        [Test]
        public void 車体自身にメッシュがなく砲塔と砲身を除くと車体の下にメッシュがなければ生成の前にErrorになる()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateMeshlessParentSettings(_workspace.CreateMeshlessParentModel(withHullMesh: false));

            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(settings.body)), Is.True);
        }

        [Test]
        public void 車体自身にメッシュがなくても砲塔と砲身を除いて車体のメッシュがあれば検証を通る()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateMeshlessParentSettings(_workspace.CreateMeshlessParentModel());

            Assert.That(YakimaTankSetupValidator.HasErrors(YakimaTankSetupValidator.Validate(settings)), Is.False);
        }

        [Test]
        public void 砲塔か砲身の対応がなければErrorになる()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.FirstTurret.turret = null;
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == YakimaTankSetupValidator.TurretField), Is.True);

            settings = _workspace.CreateSettings(_model, "NoBarrel");
            settings.FirstTurret.barrel = null;
            Assert.That(YakimaTankSetupValidator.Validate(settings).Any(d => d.Severity == SetupSeverity.Error && d.Field == YakimaTankSetupValidator.BarrelField), Is.True);
        }

        [Test]
        public void 砲塔と砲身の診断の項目名は砲塔のリストの要素0を指す()
        {
            Assert.That(YakimaTankSetupValidator.TurretField, Is.EqualTo("turrets[0].turret"));
            Assert.That(YakimaTankSetupValidator.BarrelField, Is.EqualTo("turrets[0].barrel"));
        }

        [Test]
        public void 階層パスで設定を書ける()
        {
            string path = _workspace.Folder + "/Written.asset";
            var request = new SettingsRequest
            {
                ModelPath = AssetDatabase.GetAssetPath(_model),
                BodyPath = "Hull",
                LeftWheelPaths = new[] { "Left/Wheel[0]", "Left/Wheel[1]", "Left/Wheel[2]" },
                RightWheelPaths = new[] { "Right/Wheel[0]", "Right/Wheel[1]", "Right/Wheel[2]" },
                TurretPath = TestWorkspace.TurretPath,
                BarrelPath = TestWorkspace.BarrelPath,
                OutputPrefabPath = _workspace.OutputPath
            };
            request.Values["mass"] = 1500.0;
            request.Values["centerOfMassOffset"] = new object[] { 0, -0.2, 0.1 };

            SettingsWriteResult result = YakimaTankSettingsWriter.Write(path, request);

            Assert.That(result.Errors, Is.Empty);
            var settings = AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(path);
            Assert.That(settings.leftWheels[2], Is.SameAs(_model.transform.Find("Left").GetChild(2)));
            Assert.That(settings.turrets, Has.Length.EqualTo(1), "砲塔と砲身は砲塔のリストの要素 0 に書く");
            Assert.That(settings.FirstTurret.turret, Is.SameAs(_model.transform.Find(TestWorkspace.TurretPath)));
            Assert.That(settings.FirstTurret.barrel, Is.SameAs(_model.transform.Find(TestWorkspace.BarrelPath)));
            Assert.That(settings.mass, Is.EqualTo(1500f));
            Assert.That(settings.centerOfMassOffset, Is.EqualTo(new Vector3(0f, -0.2f, 0.1f)));
            Assert.That(YakimaTankSetupValidator.Validate(settings), Is.Empty);
        }

        [Test]
        public void 解決できないパスが1つでもあれば何も書かない()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            float massBefore = settings.mass;
            var request = new SettingsRequest { BodyPath = "Left/Wheel" };
            request.Values["mass"] = 1.0;

            SettingsWriteResult result = YakimaTankSettingsWriter.Write(AssetDatabase.GetAssetPath(settings), request);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(settings.mass, Is.EqualTo(massBefore));
            Assert.That(settings.body, Is.SameAs(_model.transform.Find("Hull")));
        }

        [Test]
        public void 配置IDは設定の書き込みからは変えられない()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            var request = new SettingsRequest();
            request.Values["placementId"] = 1.0;
            Assert.That(YakimaTankSettingsWriter.Write(AssetDatabase.GetAssetPath(settings), request).Succeeded, Is.False);
        }

        // ---- 版 7（#14 T2・T2b） ----

        [Test]
        public void 演出と車両構成の項目の初期値は仕様の既定値()
        {
            var settings = ScriptableObject.CreateInstance<YakimaTankSetupSettingsV0_8>();
            try
            {
                AssertAddedInVersion7AreDefaults(settings);
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        /// <summary>基本演出 SPEC 第 2 節の既定値。</summary>
        private static void AssertAddedInVersion7AreDefaults(YakimaTankSetupSettingsV0_8 settings)
        {
            Assert.That(settings.animateRoadWheels, Is.False);
            Assert.That(settings.leftExtraWheels, Is.Empty);
            Assert.That(settings.rightExtraWheels, Is.Empty);
            Assert.That(settings.leftWheelAxis, Is.EqualTo(Vector3.right));
            Assert.That(settings.rightWheelAxis, Is.EqualTo(Vector3.right));
            Assert.That(settings.invertLeftWheels, Is.False);
            Assert.That(settings.invertRightWheels, Is.False);
            Assert.That(settings.engineLoopClip == null, Is.True);
            Assert.That(settings.engineFullLoadSpeed, Is.EqualTo(4f));
            Assert.That(settings.engineIdlePitch, Is.EqualTo(0.8f));
            Assert.That(settings.engineFullPitch, Is.EqualTo(1.4f));
            Assert.That(settings.engineIdleVolume, Is.EqualTo(0.2f));
            Assert.That(settings.engineFullVolume, Is.EqualTo(0.8f));
            Assert.That(settings.engineResponseSeconds, Is.EqualTo(0.15f));
            Assert.That(settings.fireClip == null, Is.True);
            Assert.That(settings.muzzleFlashPrefab == null, Is.True);
            Assert.That(settings.impactEffectPrefab == null, Is.True);
            Assert.That(settings.destroyedEffectPrefab == null, Is.True);
            Assert.That(settings.destroyedBurstPrefab == null, Is.True);
            Assert.That(settings.leftTrackTarget == null, Is.True);
            Assert.That(settings.rightTrackTarget == null, Is.True);
            Assert.That(settings.leftTrackClip == null, Is.True);
            Assert.That(settings.rightTrackClip == null, Is.True);
            Assert.That(settings.leftTrackCycleMeters, Is.EqualTo(1f));
            Assert.That(settings.rightTrackCycleMeters, Is.EqualTo(1f));
            Assert.That(settings.driveType, Is.EqualTo(YakimaTankDriveType.WheelCollider));
            Assert.That(settings.seatRoles, Is.EqualTo(YakimaTankCrewRoles.Driver | YakimaTankCrewRoles.Gunner | YakimaTankCrewRoles.Commander | YakimaTankCrewRoles.Loader));
            Assert.That(settings.armorZones, Is.Empty);
        }

        [Test]
        public void 今の版の設定は保存して読み直しても演出と車両構成の指定と砲塔のリストを変えない()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model, "Version7");
            var clip = new AnimationClip();
            AssetDatabase.CreateAsset(clip, _workspace.Folder + "/LeftTrack.anim");
            Transform hull = _model.transform.Find("Hull");
            Transform turret = _model.transform.Find(TestWorkspace.TurretPath);
            Transform barrel = _model.transform.Find(TestWorkspace.BarrelPath);
            settings.animateRoadWheels = true;
            settings.leftExtraWheels = new[] { _model.transform.Find("Left").GetChild(0) };
            settings.leftWheelAxis = Vector3.up;
            settings.invertRightWheels = true;
            settings.leftTrackClip = clip;
            settings.leftTrackCycleMeters = 2.5f;
            settings.engineFullPitch = 1.2f;
            settings.driveType = YakimaTankDriveType.TrackDirect;
            settings.seatRoles = YakimaTankCrewRoles.Driver | YakimaTankCrewRoles.Gunner;
            settings.armorZones = new[] { new YakimaTankArmorZone { part = hull, face = YakimaTankArmorFace.Side, value = 30f } };
            settings.turrets = new[]
            {
                new YakimaTankTurretEntry { turret = turret, barrel = barrel, muzzle = barrel },
                new YakimaTankTurretEntry { turret = hull, barrel = turret }
            };

            YakimaTankSetupSettingsV0_8 first = TestWorkspace.ReloadAsVersion(settings, YakimaTankSetupSettingsV0_8.CurrentSchemaVersion);
            TestWorkspace.Save(first);
            YakimaTankSetupSettingsV0_8 second = TestWorkspace.Reload(first);

            Assert.That(second.schemaVersion, Is.EqualTo(YakimaTankSetupSettingsV0_8.CurrentSchemaVersion));
            Assert.That(second.animateRoadWheels, Is.True);
            Assert.That(second.leftExtraWheels, Is.EqualTo(new[] { _model.transform.Find("Left").GetChild(0) }));
            Assert.That(second.leftWheelAxis, Is.EqualTo(Vector3.up));
            Assert.That(second.invertRightWheels, Is.True);
            Assert.That(second.leftTrackClip, Is.SameAs(clip));
            Assert.That(second.leftTrackCycleMeters, Is.EqualTo(2.5f));
            Assert.That(second.engineFullPitch, Is.EqualTo(1.2f));
            Assert.That(second.driveType, Is.EqualTo(YakimaTankDriveType.TrackDirect));
            Assert.That(second.seatRoles, Is.EqualTo(YakimaTankCrewRoles.Driver | YakimaTankCrewRoles.Gunner));
            Assert.That(second.armorZones, Has.Length.EqualTo(1));
            Assert.That(second.armorZones[0].part, Is.SameAs(hull));
            Assert.That(second.armorZones[0].face, Is.EqualTo(YakimaTankArmorFace.Side));
            Assert.That(second.armorZones[0].value, Is.EqualTo(30f));
            Assert.That(second.turrets, Has.Length.EqualTo(2), "読み込みだけで余分な組を消さない");
            Assert.That(second.turrets[0].turret, Is.SameAs(turret));
            Assert.That(second.turrets[0].barrel, Is.SameAs(barrel));
            Assert.That(second.turrets[0].muzzle, Is.SameAs(barrel));
            Assert.That(second.turrets[1].turret, Is.SameAs(hull));
            Assert.That(second.turrets[1].barrel, Is.SameAs(turret));
        }

        [Test]
        public void 新しく作った空の砲塔のリストは読み込みだけでは要素を足さない()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model, "NoTurret");
            settings.turrets = new YakimaTankTurretEntry[0];

            YakimaTankSetupSettingsV0_8 reloaded = TestWorkspace.ReloadAsVersion(settings, YakimaTankSetupSettingsV0_8.CurrentSchemaVersion);

            Assert.That(reloaded.turrets, Is.Empty);
            Assert.That(YakimaTankSetupValidator.Validate(reloaded).Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(reloaded.turrets)), Is.True);
        }

        [TestCase(0)]
        [TestCase(YakimaTankSetupSettingsV0_8.CurrentSchemaVersion + 1)]
        public void 版0と今より新しい版の設定は読み込んでも版を変えずErrorになる(int version)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model, "Unsupported");

            YakimaTankSetupSettingsV0_8 reloaded = TestWorkspace.ReloadAsVersion(settings, version);

            Assert.That(reloaded.schemaVersion, Is.EqualTo(version));
            Assert.That(YakimaTankSetupValidator.Validate(reloaded).Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(reloaded.schemaVersion)), Is.True);
        }

        [TestCase(0)]
        [TestCase(2)]
        public void 砲塔が1組でなければプロトタイプ以降の理由でErrorになり検証では組を変えない(int count)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            YakimaTankTurretEntry entry = settings.FirstTurret;
            settings.turrets = Enumerable.Repeat(entry, count).ToArray();

            var diagnostics = YakimaTankSetupValidator.Validate(settings);

            SetupDiagnostic error = diagnostics.Single(d => d.Field == nameof(settings.turrets));
            Assert.That(error.Severity, Is.EqualTo(SetupSeverity.Error));
            Assert.That(error.Reason, Is.EqualTo(SetupDiagnosticReason.AfterPrototype));
            Assert.That(settings.turrets, Has.Length.EqualTo(count));
        }

        [Test]
        public void 駆動方式がWheelCollider以外ならプロトタイプ以降の理由でErrorになり入力の誤りと理由を分ける()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.driveType = YakimaTankDriveType.TrackDirect;
            settings.body = null;

            var diagnostics = YakimaTankSetupValidator.Validate(settings);

            SetupDiagnostic drive = diagnostics.Single(d => d.Field == nameof(settings.driveType));
            Assert.That(drive.Severity, Is.EqualTo(SetupSeverity.Error));
            Assert.That(drive.Reason, Is.EqualTo(SetupDiagnosticReason.AfterPrototype));
            Assert.That(diagnostics.Single(d => d.Field == nameof(settings.body)).Reason, Is.EqualTo(SetupDiagnosticReason.Input));
        }

        [TestCase(YakimaTankCrewRoles.Gunner | YakimaTankCrewRoles.Commander | YakimaTankCrewRoles.Loader)]
        [TestCase(YakimaTankCrewRoles.Driver | YakimaTankCrewRoles.Commander | YakimaTankCrewRoles.Loader)]
        [TestCase(YakimaTankCrewRoles.Commander | YakimaTankCrewRoles.Loader)]
        [TestCase((YakimaTankCrewRoles)0)]
        public void 座席のロールに操縦か砲手がなければプロトタイプ以降の理由でErrorになる(YakimaTankCrewRoles roles)
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.seatRoles = roles;

            SetupDiagnostic error = YakimaTankSetupValidator.Validate(settings).Single(d => d.Field == nameof(settings.seatRoles));

            Assert.That(error.Severity, Is.EqualTo(SetupSeverity.Error));
            Assert.That(error.Reason, Is.EqualTo(SetupDiagnosticReason.AfterPrototype));
        }

        [Test]
        public void 座席のロールが操縦と砲手だけでも通る()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.seatRoles = YakimaTankCrewRoles.Driver | YakimaTankCrewRoles.Gunner;
            Assert.That(YakimaTankSetupValidator.Validate(settings), Is.Empty);
        }

        [Test]
        public void ロールの定義では操縦は走行で砲手は照準と発射を持ち車長と装填手は操作を持たない()
        {
            Assert.That(YakimaTankCrewRoleDefinition.Operations(YakimaTankCrewRoles.Driver), Is.EqualTo(YakimaTankCrewOperations.Drive));
            Assert.That(YakimaTankCrewRoleDefinition.Operations(YakimaTankCrewRoles.Gunner), Is.EqualTo(YakimaTankCrewOperations.Aim | YakimaTankCrewOperations.Fire));
            Assert.That(YakimaTankCrewRoleDefinition.Operations(YakimaTankCrewRoles.Commander), Is.EqualTo(YakimaTankCrewOperations.None));
            Assert.That(YakimaTankCrewRoleDefinition.Operations(YakimaTankCrewRoles.Loader), Is.EqualTo(YakimaTankCrewOperations.None));
            Assert.That(YakimaTankCrewRoleDefinition.Operations(YakimaTankCrewRoles.Driver | YakimaTankCrewRoles.Gunner), Is.EqualTo(YakimaTankCrewOperations.All));
        }

        [Test]
        public void 装甲の要素があれば今は使わない理由のWarningになり生成は止めない()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.armorZones = new[] { new YakimaTankArmorZone { part = _model.transform.Find("Hull"), face = YakimaTankArmorFace.Front, value = 100f } };

            var diagnostics = YakimaTankSetupValidator.Validate(settings);

            Assert.That(YakimaTankSetupValidator.HasErrors(diagnostics), Is.False);
            SetupDiagnostic warning = diagnostics.Single(d => d.Field == nameof(settings.armorZones));
            Assert.That(warning.Severity, Is.EqualTo(SetupSeverity.Warning));
            Assert.That(warning.Reason, Is.EqualTo(SetupDiagnosticReason.NotUsedYet));
        }

        [Test]
        public void 砲身だけの書き込みは要素0の砲身だけを変え砲塔と砲口と2組目は残す()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            Transform hull = _model.transform.Find("Hull");
            Transform turret = _model.transform.Find(TestWorkspace.TurretPath);
            Transform barrel = _model.transform.Find(TestWorkspace.BarrelPath);
            settings.turrets = new[]
            {
                new YakimaTankTurretEntry { turret = turret, barrel = barrel, muzzle = barrel },
                new YakimaTankTurretEntry { turret = hull, barrel = turret }
            };
            TestWorkspace.Save(settings);

            SettingsWriteResult result = YakimaTankSettingsWriter.Write(AssetDatabase.GetAssetPath(settings), new SettingsRequest { BarrelPath = "Hull" });

            Assert.That(result.Errors, Is.Empty);
            Assert.That(settings.turrets, Has.Length.EqualTo(2));
            Assert.That(settings.turrets[0].turret, Is.SameAs(turret));
            Assert.That(settings.turrets[0].barrel, Is.SameAs(hull));
            Assert.That(settings.turrets[0].muzzle, Is.SameAs(barrel));
            Assert.That(settings.turrets[1].turret, Is.SameAs(hull));
            Assert.That(settings.turrets[1].barrel, Is.SameAs(turret));
        }

        [Test]
        public void 砲塔のリストが空なら砲塔の書き込みがないか両方を空にする書き込みでは要素を作らない()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.turrets = new YakimaTankTurretEntry[0];
            TestWorkspace.Save(settings);
            string path = AssetDatabase.GetAssetPath(settings);

            var values = new SettingsRequest();
            values.Values["mass"] = 1500.0;
            Assert.That(YakimaTankSettingsWriter.Write(path, values).Errors, Is.Empty);
            Assert.That(settings.turrets, Is.Empty, "砲塔を書かない要求で要素を作った");

            Assert.That(YakimaTankSettingsWriter.Write(path, new SettingsRequest { TurretPath = string.Empty, BarrelPath = string.Empty }).Errors, Is.Empty);
            Assert.That(settings.turrets, Is.Empty, "両方を空にする要求で要素を作った");
        }

        // ---- 型つきの書き込み（#14 T3） ----

        /// <summary>演出の素材と部位。</summary>
        private sealed class EffectAssets
        {
            public GameObject Model;
            public AudioClip Engine;
            public AudioClip Fire;
            public AnimationClip LeftClip;
            public AnimationClip RightClip;
            public string ClipsPath;
            public GameObject Flash;
            public GameObject Impact;
            public GameObject Destroyed;
            public GameObject Burst;
        }

        private EffectAssets CreateEffectAssets()
        {
            AnimationClip[] clips = _workspace.CreateClips("Tracks", "LeftTrack", "RightTrack");
            return new EffectAssets
            {
                Model = _workspace.CreateModel("EffectTank", withEffectParts: true),
                Engine = _workspace.CreateAudioClip("Engine"),
                Fire = _workspace.CreateAudioClip("Fire"),
                LeftClip = clips[0],
                RightClip = clips[1],
                ClipsPath = AssetDatabase.GetAssetPath(clips[0]),
                Flash = _workspace.CreateEffectPrefab("Flash"),
                Impact = _workspace.CreateEffectPrefab("Impact"),
                Destroyed = _workspace.CreateEffectPrefab("Destroyed"),
                Burst = _workspace.CreateEffectPrefab("Burst")
            };
        }

        private static SettingsAssetReference Ref(Object asset, string name = null)
        {
            return new SettingsAssetReference { Path = AssetDatabase.GetAssetPath(asset), Name = name };
        }

        /// <summary>演出の素材と対象と回すだけの輪を全部書く要求。</summary>
        private static SettingsRequest FullEffectsRequest(EffectAssets assets)
        {
            var request = new SettingsRequest();
            request.Assets[nameof(YakimaTankSetupSettingsV0_8.engineLoopClip)] = Ref(assets.Engine);
            request.Assets[nameof(YakimaTankSetupSettingsV0_8.fireClip)] = Ref(assets.Fire);
            request.Assets[nameof(YakimaTankSetupSettingsV0_8.leftTrackClip)] = Ref(assets.LeftClip, "LeftTrack");
            request.Assets[nameof(YakimaTankSetupSettingsV0_8.rightTrackClip)] = Ref(assets.RightClip, "RightTrack");
            request.Assets[nameof(YakimaTankSetupSettingsV0_8.muzzleFlashPrefab)] = Ref(assets.Flash);
            request.Assets[nameof(YakimaTankSetupSettingsV0_8.impactEffectPrefab)] = Ref(assets.Impact);
            request.Assets[nameof(YakimaTankSetupSettingsV0_8.destroyedEffectPrefab)] = Ref(assets.Destroyed);
            request.Assets[nameof(YakimaTankSetupSettingsV0_8.destroyedBurstPrefab)] = Ref(assets.Burst);
            request.ModelReferences[nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget)] = TestWorkspace.LeftTrackPath;
            request.ModelReferences[nameof(YakimaTankSetupSettingsV0_8.rightTrackTarget)] = TestWorkspace.RightTrackPath;
            request.ModelReferenceArrays[nameof(YakimaTankSetupSettingsV0_8.leftExtraWheels)] = new[] { "LeftExtra/Wheel[1]", "LeftExtra/Wheel[0]" };
            request.ModelReferenceArrays[nameof(YakimaTankSetupSettingsV0_8.rightExtraWheels)] = new[] { "RightExtra/Wheel" };
            return request;
        }

        [Test]
        public void 音と複数のクリップとエフェクトと左右の対象と回すだけの輪を書くと保存して読み直しても同じ参照になる()
        {
            EffectAssets assets = CreateEffectAssets();
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(assets.Model, "Effects");
            Transform root = assets.Model.transform;
            Transform[] leftWheels = settings.leftWheels.ToArray();
            SettingsRequest request = FullEffectsRequest(assets);
            request.Values[nameof(YakimaTankSetupSettingsV0_8.animateRoadWheels)] = true;
            request.Values[nameof(YakimaTankSetupSettingsV0_8.invertRightWheels)] = true;
            request.Values[nameof(YakimaTankSetupSettingsV0_8.rightTrackCycleMeters)] = 2.5;
            request.Values[nameof(YakimaTankSetupSettingsV0_8.leftWheelAxis)] = new object[] { 0, 1, 0 };

            SettingsWriteResult result = YakimaTankSettingsWriter.Write(AssetDatabase.GetAssetPath(settings), request);

            Assert.That(result.Errors, Is.Empty);
            YakimaTankSetupSettingsV0_8 reloaded = TestWorkspace.Reload(settings);
            Assert.That(reloaded.engineLoopClip, Is.SameAs(assets.Engine));
            Assert.That(reloaded.fireClip, Is.SameAs(assets.Fire));
            Assert.That(reloaded.leftTrackClip, Is.SameAs(assets.LeftClip), "同じファイルの中のクリップを名前で選ぶ");
            Assert.That(reloaded.rightTrackClip, Is.SameAs(assets.RightClip));
            Assert.That(reloaded.muzzleFlashPrefab, Is.SameAs(assets.Flash));
            Assert.That(reloaded.impactEffectPrefab, Is.SameAs(assets.Impact));
            Assert.That(reloaded.destroyedEffectPrefab, Is.SameAs(assets.Destroyed));
            Assert.That(reloaded.destroyedBurstPrefab, Is.SameAs(assets.Burst));
            Assert.That(reloaded.leftTrackTarget, Is.SameAs(root.Find(TestWorkspace.LeftTrackPath).GetComponent<SkinnedMeshRenderer>()));
            Assert.That(reloaded.rightTrackTarget, Is.SameAs(root.Find(TestWorkspace.RightTrackPath).GetComponent<SkinnedMeshRenderer>()));
            Assert.That(reloaded.leftExtraWheels, Is.EqualTo(new[] { root.Find("LeftExtra").GetChild(1), root.Find("LeftExtra").GetChild(0) }), "書いた順番のまま");
            Assert.That(reloaded.rightExtraWheels, Is.EqualTo(new[] { root.Find("RightExtra").GetChild(0) }));
            Assert.That(reloaded.animateRoadWheels, Is.True);
            Assert.That(reloaded.invertLeftWheels, Is.False);
            Assert.That(reloaded.invertRightWheels, Is.True);
            Assert.That(reloaded.rightTrackCycleMeters, Is.EqualTo(2.5f));
            Assert.That(reloaded.leftWheelAxis, Is.EqualTo(Vector3.up));
            Assert.That(reloaded.leftWheels, Is.EqualTo(leftWheels), "書かない対応は変えない");
        }

        [Test]
        public void 省略した項目は今の値を残し値をnullにした項目は空にする()
        {
            EffectAssets assets = CreateEffectAssets();
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(assets.Model, "Effects");
            string path = AssetDatabase.GetAssetPath(settings);
            Assert.That(YakimaTankSettingsWriter.Write(path, FullEffectsRequest(assets)).Errors, Is.Empty);
            Transform turret = assets.Model.transform.Find(TestWorkspace.TurretPath);

            var clear = new SettingsRequest();
            clear.Assets[nameof(YakimaTankSetupSettingsV0_8.engineLoopClip)] = null;
            clear.Assets[nameof(YakimaTankSetupSettingsV0_8.leftTrackClip)] = null;
            clear.Assets[nameof(YakimaTankSetupSettingsV0_8.muzzleFlashPrefab)] = null;
            clear.ModelReferences[nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget)] = null;
            clear.ModelReferenceArrays[nameof(YakimaTankSetupSettingsV0_8.leftExtraWheels)] = null;
            clear.ModelReferences[YakimaTankSetupValidator.BarrelField] = null;
            SettingsWriteResult result = YakimaTankSettingsWriter.Write(path, clear);

            Assert.That(result.Errors, Is.Empty);
            YakimaTankSetupSettingsV0_8 reloaded = TestWorkspace.Reload(settings);
            Assert.That(reloaded.engineLoopClip == null, Is.True);
            Assert.That(reloaded.leftTrackClip == null, Is.True);
            Assert.That(reloaded.muzzleFlashPrefab == null, Is.True);
            Assert.That(reloaded.leftTrackTarget == null, Is.True);
            Assert.That(reloaded.leftExtraWheels, Is.Empty);
            Assert.That(reloaded.FirstTurret.barrel == null, Is.True);
            Assert.That(reloaded.fireClip, Is.SameAs(assets.Fire), "省略した素材は残す");
            Assert.That(reloaded.rightTrackClip, Is.SameAs(assets.RightClip));
            Assert.That(reloaded.impactEffectPrefab, Is.SameAs(assets.Impact));
            Assert.That(reloaded.rightTrackTarget, Is.Not.Null, "省略した対象は残す");
            Assert.That(reloaded.rightExtraWheels, Has.Length.EqualTo(1), "省略した輪は残す");
            Assert.That(reloaded.FirstTurret.turret, Is.SameAs(turret), "省略した砲塔は残す");
        }

        [TestCase("型の違う素材")]
        [TestCase("1つに決まらないクリップ")]
        [TestCase("ないサブアセット")]
        [TestCase("ないファイルの素材")]
        [TestCase("書けない素材の項目")]
        [TestCase("Prefabの項目にクリップ")]
        [TestCase("解けない回すだけの輪")]
        [TestCase("回すだけの輪の配列の中の空")]
        [TestCase("SkinnedMeshRendererのない対象")]
        [TestCase("要素0の砲口")]
        [TestCase("要素1の砲身")]
        [TestCase("2通りで指した砲塔")]
        [TestCase("書けない参照の項目")]
        [TestCase("boolの項目に数")]
        [TestCase("数の項目にbool")]
        [TestCase("許していないbool")]
        public void 不正な指定が1つでもあればほかの項目もファイルも変えない(string invalid)
        {
            EffectAssets assets = CreateEffectAssets();
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(assets.Model, "Effects");
            string path = TestWorkspace.Save(settings);
            string before = TestWorkspace.Hash(path);
            float massBefore = settings.mass;
            Transform barrelBefore = settings.FirstTurret.barrel;

            var request = new SettingsRequest { BarrelPath = "Hull" };
            request.Values[nameof(YakimaTankSetupSettingsV0_8.mass)] = 1500.0;
            request.Values[nameof(YakimaTankSetupSettingsV0_8.animateRoadWheels)] = true;
            request.Assets[nameof(YakimaTankSetupSettingsV0_8.fireClip)] = Ref(assets.Fire);
            request.Assets[nameof(YakimaTankSetupSettingsV0_8.rightTrackClip)] = Ref(assets.RightClip, "RightTrack");
            request.ModelReferences[nameof(YakimaTankSetupSettingsV0_8.rightTrackTarget)] = TestWorkspace.RightTrackPath;
            request.ModelReferenceArrays[nameof(YakimaTankSetupSettingsV0_8.rightExtraWheels)] = new[] { "RightExtra/Wheel" };
            switch (invalid)
            {
                case "型の違う素材":
                    request.Assets[nameof(YakimaTankSetupSettingsV0_8.leftTrackClip)] = Ref(assets.Engine);
                    break;
                case "1つに決まらないクリップ":
                    request.Assets[nameof(YakimaTankSetupSettingsV0_8.leftTrackClip)] = new SettingsAssetReference { Path = assets.ClipsPath };
                    break;
                case "ないサブアセット":
                    request.Assets[nameof(YakimaTankSetupSettingsV0_8.leftTrackClip)] = new SettingsAssetReference { Path = assets.ClipsPath, Name = "NoSuchClip" };
                    break;
                case "ないファイルの素材":
                    request.Assets[nameof(YakimaTankSetupSettingsV0_8.engineLoopClip)] = new SettingsAssetReference { Path = _workspace.Folder + "/NoSuch.wav" };
                    break;
                case "書けない素材の項目":
                    request.Assets[nameof(YakimaTankSetupSettingsV0_8.modelPrefab)] = Ref(assets.Model);
                    break;
                case "Prefabの項目にクリップ":
                    request.Assets[nameof(YakimaTankSetupSettingsV0_8.impactEffectPrefab)] = Ref(assets.LeftClip, "LeftTrack");
                    break;
                case "解けない回すだけの輪":
                    request.ModelReferenceArrays[nameof(YakimaTankSetupSettingsV0_8.leftExtraWheels)] = new[] { "LeftExtra/Wheel" };
                    break;
                case "回すだけの輪の配列の中の空":
                    request.ModelReferenceArrays[nameof(YakimaTankSetupSettingsV0_8.leftExtraWheels)] = new[] { "LeftExtra/Wheel[0]", null };
                    break;
                case "SkinnedMeshRendererのない対象":
                    request.ModelReferences[nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget)] = "Hull";
                    break;
                case "要素0の砲口":
                    request.ModelReferences[YakimaTankSetupValidator.ElementField(nameof(YakimaTankSetupSettingsV0_8.turrets), 0, nameof(YakimaTankTurretEntry.muzzle))] = TestWorkspace.BarrelPath;
                    break;
                case "要素1の砲身":
                    request.ModelReferences[YakimaTankSetupValidator.ElementField(nameof(YakimaTankSetupSettingsV0_8.turrets), 1, nameof(YakimaTankTurretEntry.barrel))] = TestWorkspace.BarrelPath;
                    break;
                case "2通りで指した砲塔":
                    request.ModelReferences[YakimaTankSetupValidator.BarrelField] = TestWorkspace.BarrelPath;
                    break;
                case "書けない参照の項目":
                    request.ModelReferences[nameof(YakimaTankSetupSettingsV0_8.body)] = "Hull";
                    break;
                case "boolの項目に数":
                    request.Values[nameof(YakimaTankSetupSettingsV0_8.invertLeftWheels)] = 1.0;
                    break;
                case "数の項目にbool":
                    request.Values[nameof(YakimaTankSetupSettingsV0_8.engineFullPitch)] = true;
                    break;
                case "許していないbool":
                    request.Values[nameof(YakimaTankSetupSettingsV0_8.hasPlacement)] = true;
                    break;
                default:
                    Assert.Fail("テストの場合がない: " + invalid);
                    break;
            }

            SettingsWriteResult result = YakimaTankSettingsWriter.Write(path, request);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Errors, Is.Not.Empty);
            Assert.That(result.Written, Is.Empty);
            Assert.That(settings.mass, Is.EqualTo(massBefore));
            Assert.That(settings.animateRoadWheels, Is.False);
            Assert.That(settings.fireClip == null && settings.rightTrackClip == null && settings.rightTrackTarget == null, Is.True, "正しい列も書かない");
            Assert.That(settings.rightExtraWheels, Is.Empty);
            Assert.That(settings.FirstTurret.barrel, Is.SameAs(barrelBefore));
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(before), "ファイルを書き換えた");
        }

        [Test]
        public void 配置の情報は値と参照と素材のどの書き方でも書けない()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.placementId = "placement-t3";
            settings.hasPlacement = true;
            settings.placementPosition = new Vector3(1f, 2f, 3f);
            settings.placementRotation = new Vector3(0f, 90f, 0f);
            string path = TestWorkspace.Save(settings);
            string before = TestWorkspace.Hash(path);

            var requests = new[]
            {
                new SettingsRequest(), new SettingsRequest(), new SettingsRequest(), new SettingsRequest(),
                new SettingsRequest(), new SettingsRequest(), new SettingsRequest(), new SettingsRequest()
            };
            requests[0].Values[nameof(YakimaTankSetupSettingsV0_8.hasPlacement)] = false;
            requests[1].Values[nameof(YakimaTankSetupSettingsV0_8.placementPosition)] = new object[] { 0, 0, 0 };
            requests[2].Values[nameof(YakimaTankSetupSettingsV0_8.placementRotation)] = new object[] { 0, 0, 0 };
            requests[3].Values[nameof(YakimaTankSetupSettingsV0_8.placementId)] = "other";
            requests[4].Values[nameof(YakimaTankSetupSettingsV0_8.schemaVersion)] = 6.0;
            requests[5].ModelReferences[nameof(YakimaTankSetupSettingsV0_8.placementId)] = "Hull";
            requests[6].ModelReferenceArrays[nameof(YakimaTankSetupSettingsV0_8.placementPosition)] = new[] { "Hull" };
            requests[7].Assets[nameof(YakimaTankSetupSettingsV0_8.placementId)] = Ref(_model);

            for (int i = 0; i < requests.Length; i++)
            {
                Assert.That(YakimaTankSettingsWriter.Write(path, requests[i]).Succeeded, Is.False, "要求 " + i);
            }

            Assert.That(settings.placementId, Is.EqualTo("placement-t3"));
            Assert.That(settings.hasPlacement, Is.True);
            Assert.That(settings.placementPosition, Is.EqualTo(new Vector3(1f, 2f, 3f)));
            Assert.That(settings.placementRotation, Is.EqualTo(new Vector3(0f, 90f, 0f)));
            Assert.That(settings.schemaVersion, Is.EqualTo(YakimaTankSetupSettingsV0_8.CurrentSchemaVersion));
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(before));
        }

        [Test]
        public void 砲塔のリストの要素0は要素を指す名前でも書け空のリストには要素0を作る()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            string path = AssetDatabase.GetAssetPath(settings);
            Transform hull = _model.transform.Find("Hull");
            Transform turret = _model.transform.Find(TestWorkspace.TurretPath);
            Transform barrel = _model.transform.Find(TestWorkspace.BarrelPath);

            var barrelOnly = new SettingsRequest();
            barrelOnly.ModelReferences[YakimaTankSetupValidator.BarrelField] = "Hull";
            Assert.That(YakimaTankSettingsWriter.Write(path, barrelOnly).Errors, Is.Empty);
            Assert.That(settings.FirstTurret.turret, Is.SameAs(turret), "書かない砲塔は残す");
            Assert.That(settings.FirstTurret.barrel, Is.SameAs(hull));

            var clearTurret = new SettingsRequest();
            clearTurret.ModelReferences[YakimaTankSetupValidator.TurretField] = null;
            Assert.That(YakimaTankSettingsWriter.Write(path, clearTurret).Errors, Is.Empty);
            Assert.That(settings.FirstTurret.turret == null, Is.True);
            Assert.That(settings.FirstTurret.barrel, Is.SameAs(hull));

            settings.turrets = new YakimaTankTurretEntry[0];
            TestWorkspace.Save(settings);
            var both = new SettingsRequest();
            both.ModelReferences[YakimaTankSetupValidator.TurretField] = TestWorkspace.TurretPath;
            both.ModelReferences[YakimaTankSetupValidator.BarrelField] = TestWorkspace.BarrelPath;
            Assert.That(YakimaTankSettingsWriter.Write(path, both).Errors, Is.Empty);
            YakimaTankSetupSettingsV0_8 reloaded = TestWorkspace.Reload(settings);
            Assert.That(reloaded.turrets, Has.Length.EqualTo(1));
            Assert.That(reloaded.FirstTurret.turret, Is.SameAs(turret));
            Assert.That(reloaded.FirstTurret.barrel, Is.SameAs(barrel));
            Assert.That(reloaded.FirstTurret.muzzle == null, Is.True);
        }

        [Test]
        public void 同じ名前のクリップが並ぶときは名前では決めずlocal_file_IDで1つに決められる()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            string path = AssetDatabase.GetAssetPath(settings);
            AnimationClip[] clips = _workspace.CreateClips("Duplicated", "Track", "Track");
            string clipsPath = AssetDatabase.GetAssetPath(clips[0]);
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(clips[1], out string _, out long secondId), Is.True);

            var byName = new SettingsRequest();
            byName.Assets[nameof(YakimaTankSetupSettingsV0_8.leftTrackClip)] = new SettingsAssetReference { Path = clipsPath, Name = "Track" };
            SettingsWriteResult ambiguous = YakimaTankSettingsWriter.Write(path, byName);
            Assert.That(ambiguous.Succeeded, Is.False);
            StringAssert.Contains(secondId.ToString(), ambiguous.Errors.Single(), "候補の local file ID を返す");
            Assert.That(settings.leftTrackClip == null, Is.True);

            var byId = new SettingsRequest();
            byId.Assets[nameof(YakimaTankSetupSettingsV0_8.leftTrackClip)] = new SettingsAssetReference { Path = clipsPath, Name = "Track", LocalFileId = secondId };
            Assert.That(YakimaTankSettingsWriter.Write(path, byId).Errors, Is.Empty);
            Assert.That(TestWorkspace.Reload(settings).leftTrackClip, Is.SameAs(clips[1]));
        }

        [Test]
        public void 元のモデルがない設定には砲塔も演出の対象も書けない()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);
            settings.modelPrefab = null;
            string path = TestWorkspace.Save(settings);
            Transform barrel = settings.FirstTurret.barrel;

            var turret = new SettingsRequest { BarrelPath = "Hull" };
            var target = new SettingsRequest();
            target.ModelReferences[nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget)] = TestWorkspace.LeftTrackPath;
            var wheels = new SettingsRequest();
            wheels.ModelReferenceArrays[nameof(YakimaTankSetupSettingsV0_8.leftExtraWheels)] = new[] { "Left/Wheel[0]" };

            foreach (SettingsRequest request in new[] { turret, target, wheels })
            {
                SettingsWriteResult result = YakimaTankSettingsWriter.Write(path, request);
                Assert.That(result.Succeeded, Is.False);
                StringAssert.Contains("元のモデルが要ります", result.Errors.Single());
            }

            Assert.That(settings.FirstTurret.barrel, Is.SameAs(barrel));
        }
    }
}
