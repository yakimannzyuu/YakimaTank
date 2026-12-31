using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Navigation = Yakimannzyuu.YakimaTank.Editor.YakimaTankDiagnosticNavigation;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;
using Step = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupStep;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>診断の件数・表示する行・移動先と、Error の間の生成の停止（SUP-DIA-01・SUP-WIN-01）。見た目は人が確かめる。</summary>
    public sealed class YakimaTankSetupDiagnosticNavigationTests
    {
        private TestWorkspace _workspace;
        private GameObject _model;
        private Settings _settings;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _model = _workspace.CreateTrackModel();
            _settings = _workspace.CreateSettings(_model);
        }

        [TearDown]
        public void TearDown()
        {
            YakimaTankSetupValidator.LayerLookupForTests = null;
            _workspace.Dispose();
        }

        [Test]
        public void 左右で同じ転輪の診断は1件のまま両方の行に出て側と番号とパスを持ちそれぞれへ移れる()
        {
            _settings.rightWheels = new[] { _settings.rightWheels[0], _settings.leftWheels[2], _settings.rightWheels[1] };

            YakimaTankDiagnosticEntry entry = Navigation.Collect(_settings).Single();

            Assert.That(entry.IsError, Is.True);
            Assert.That(entry.Step, Is.EqualTo(Step.Model));
            Assert.That(entry.Rows, Is.EqualTo(new[] { "leftWheels[2]", "rightWheels[1]" }));
            Assert.That(entry.Places.Select(place => (place.Side, place.Index, place.Path)), Is.EqualTo(new[]
            {
                ((YakimaTankPartSide?)YakimaTankPartSide.Left, 2, "Left/Wheel[2]"),
                ((YakimaTankPartSide?)YakimaTankPartSide.Right, 1, "Left/Wheel[2]")
            }));
            WithWindow(_settings, window =>
            {
                foreach (YakimaTankDiagnosticPlace place in entry.Places)
                {
                    window.GoTo("mass");
                    window.GoTo(entry, place);
                    Assert.That(StepOf(window), Is.EqualTo(Step.Model));
                    Assert.That(window.Marked, Is.EqualTo(place.Field));
                }
            });
        }

        [Test]
        public void 片側だけの空の要素はその側のその番号の行だけに出る()
        {
            _settings.rightWheels[1] = null;

            YakimaTankDiagnosticEntry entry = Navigation.Collect(_settings).Single();

            Assert.That(entry.Rows, Is.EqualTo(new[] { "rightWheels[1]" }));
            Assert.That(entry.Places.Single().Side, Is.EqualTo(YakimaTankPartSide.Right));
            Assert.That(entry.Places.Single().Path, Is.Null);
        }

        [Test]
        public void 片側の列が空ならその側の見出しだけに出る()
        {
            _settings.leftWheels = new Transform[0];

            Assert.That(Navigation.Collect(_settings).Single().Rows, Is.EqualTo(new[] { "leftWheels" }));
        }

        [Test]
        public void 診断の後に配列が変わると同じ部位の新しい番号へ移り決められなければ見出しへ移る()
        {
            Transform hull = _model.transform.Find("Hull");
            Transform[] left = _settings.leftWheels.ToArray();
            _settings.leftWheels = new[] { left[0], hull, left[1] };
            YakimaTankDiagnosticPlace place = Navigation.Collect(_settings).First(entry => entry.IsError).Places.Single();
            Assert.That(place.Locate(_settings), Is.EqualTo("leftWheels[1]"));

            _settings.leftWheels = new[] { left[0], left[2], hull, left[1] };
            Assert.That(place.Locate(_settings), Is.EqualTo("leftWheels[2]"), "前に足した");
            _settings.leftWheels = new[] { left[0], left[1] };
            Assert.That(place.Locate(_settings), Is.EqualTo("leftWheels"), "外した。同じ番号の別の輪を選ばない");
            _settings.leftWheels = new[] { hull, left[1], hull };
            Assert.That(place.Locate(_settings), Is.EqualTo("leftWheels"), "2 つある");
            _settings.leftWheels = new Transform[0];
            Assert.That(place.Locate(_settings), Is.EqualTo("leftWheels"), "範囲外");

            _settings.leftWheels = new[] { left[0], null, left[1] };
            place = Navigation.Collect(_settings).First(entry => entry.IsError).Places.Single();
            _settings.leftWheels = new[] { left[0], left[2], null, left[1] };
            Assert.That(place.Locate(_settings), Is.EqualTo("leftWheels"), "空の要素は見分けられない");
        }

        [Test]
        public void 欄のない全体の診断は一覧の先頭に出て手順8に数える()
        {
            YakimaTankSetupValidator.LayerLookupForTests = name => -1;
            _settings.body = null;

            IReadOnlyList<YakimaTankDiagnosticEntry> entries = Navigation.Collect(_settings);

            Assert.That(entries.Select(entry => entry.Diagnostic.Field), Is.EqualTo(new[] { string.Empty, "body" }));
            Assert.That(entries[0].Step, Is.EqualTo(Step.Output));
            Assert.That(entries[0].NeedsInspector, Is.False);
            WithWindow(_settings, window =>
            {
                window.GoTo(entries[0], entries[0].Places[0]);
                Assert.That(StepOf(window), Is.EqualTo(Step.Output));
            });
        }

        [Test]
        public void 編集欄のない項目は手順8に数えInspectorへ案内し今の値を示す()
        {
            _settings.driveType = YakimaTankDriveType.TrackDirect;
            _settings.seatRoles = YakimaTankCrewRoles.Driver;
            _settings.turrets = new[] { _settings.turrets[0], _settings.turrets[0] };
            _settings.armorZones = new[] { new YakimaTankArmorZone { part = _model.transform.Find("Hull") } };

            IReadOnlyList<YakimaTankDiagnosticEntry> entries = Navigation.Collect(_settings);

            Assert.That(entries.Select(entry => entry.Diagnostic.Field), Is.EqualTo(new[] { "driveType", "turrets", "seatRoles", "armorZones" }));
            Assert.That(entries.Select(entry => entry.Step), Is.All.EqualTo(Step.Output));
            Assert.That(entries.Select(entry => entry.NeedsInspector), Is.All.True);
            Assert.That(entries.Select(entry => Navigation.CurrentValue(_settings, entry.Diagnostic.Field)), Is.EqualTo(new[] { "TrackDirect", "2 組", "Driver", "1 個" }));
        }

        [Test]
        public void 砲塔が0組の診断は手順1の砲塔の欄に出る()
        {
            _settings.turrets = new YakimaTankTurretEntry[0];

            YakimaTankDiagnosticEntry entry = Navigation.Collect(_settings).Single();

            Assert.That(entry.Step, Is.EqualTo(Step.Model));
            Assert.That(entry.Rows, Is.EqualTo(new[] { YakimaTankSetupValidator.TurretField }));
            Assert.That(entry.NeedsInspector, Is.False);
        }

        [Test]
        public void 左右の本数差と装甲だけならWarningで生成でき手順の印に数が出てほかの手順は診断なし()
        {
            _settings.rightWheels = _settings.rightWheels.Take(2).ToArray();
            _settings.armorZones = new[] { new YakimaTankArmorZone { part = _model.transform.Find("Hull") } };

            IReadOnlyList<YakimaTankDiagnosticEntry> entries = Navigation.Collect(_settings);

            Assert.That(entries.Select(entry => entry.IsError), Is.EqualTo(new[] { false, false }));
            Assert.That(entries[0].Rows, Is.EqualTo(new[] { "leftWheels", "rightWheels" }));
            Assert.That(Navigation.Mark(entries, Step.Model, null), Is.EqualTo("（Warning 1）"));
            Assert.That(Navigation.Mark(entries, Step.Output, null), Is.EqualTo("（Warning 1）"));
            Assert.That(Navigation.Mark(entries, Step.Drive, 0), Is.EqualTo("（既定）"));
            Assert.That(YakimaTankSetupService.Plan(_settings).CanWrite, Is.True);
        }

        [Test]
        public void 手順の印はErrorをWarningより優先しなければ変更の数かチェックになる()
        {
            _settings.rightWheels = new[] { _settings.rightWheels[0], null };
            _settings.mass = 0f;
            _settings.damage = -1f;
            _settings.maxHealth = 0f;
            IReadOnlyList<YakimaTankDiagnosticEntry> entries = Navigation.Collect(_settings);

            Assert.That(Navigation.Mark(entries, Step.Model, null), Is.EqualTo("（Error 1）"), "本数差の Warning もある");
            Assert.That(Navigation.Mark(entries, Step.Drive, 1), Is.EqualTo("（Error 1）"));
            Assert.That(Navigation.Mark(entries, Step.Life, 2), Is.EqualTo("（Error 2）"));
            Assert.That(Navigation.Mark(entries, Step.Weapon, 3), Is.EqualTo("（変更 3）"));
            Assert.That(Navigation.Mark(entries, Step.Output, null), Is.EqualTo(" ✓"));
            Assert.That(Navigation.CountText(entries, true), Is.EqualTo("Error 4・Warning 1"));
        }

        [Test]
        public void 転輪にメッシュがない診断は手順1だけに数え半径と輪の行の両方に出る()
        {
            _model = TestWorkspace.EditModel(_model, root => new GameObject("Empty").transform.SetParent(root.Find("Left"), false));
            _settings.leftWheels = new[] { _settings.leftWheels[0], _settings.leftWheels[1], _model.transform.Find("Left/Empty") };

            YakimaTankDiagnosticEntry entry = Navigation.Collect(_settings).Single();

            Assert.That(entry.Step, Is.EqualTo(Step.Model));
            Assert.That(entry.Rows, Is.EqualTo(new[] { "wheelRadius", "leftWheels[2]" }));
            Assert.That(entry.Places.Select(place => place.Field), Is.EqualTo(new[] { "wheelRadius", "leftWheels[2]" }));
        }

        [Test]
        public void メッシュのない転輪が何個あっても手順1のError1件で最初の問題から手順1の半径の欄に入力できる()
        {
            Settings settings = _workspace.CreateBoneWheelSettings(_workspace.CreateBoneWheelModel());

            IReadOnlyList<YakimaTankDiagnosticEntry> entries = Navigation.Collect(settings);

            Assert.That(entries.Single().Rows, Is.EqualTo(new[] { "wheelRadius", "leftWheels", "rightWheels" }));
            Assert.That(Navigation.Mark(entries, Step.Model, null), Is.EqualTo("（Error 1）"));
            Assert.That(Navigation.Mark(entries, Step.Drive, 0), Is.EqualTo("（既定）"));
            WithShownWindow(settings, window =>
            {
                window.GoTo(window.Diagnostics[0], window.Diagnostics[0].Places[0]);
                Draw(window);
                Assert.That(StepOf(window), Is.EqualTo(Step.Model));
                Assert.That(window.FocusedRow, Is.EqualTo("wheelRadius"));

                Assert.That(YakimaTankSetupWindow.FirstError(window.Diagnostics), Does.Contain("6 個").And.Not.Contain("Wheel.001"), "下の帯には対象の一覧を出さない");

                Type(window, "0.45");

                Assert.That(settings.wheelRadius, Is.EqualTo(0.45f));
                Assert.That(window.FocusedRow, Is.EqualTo("wheelRadius"), "Error が消えて下の行が減っても、入力中の欄から外れない");
                Assert.That(window.CanGenerate, Is.True);

                Assert.That(window.GoTo("wheelRadius"), Is.True);
                Assert.That(StepOf(window), Is.EqualTo(Step.Drive), "識別子からは手順 2 の同じ項目へ移る");
                Draw(window);
                Type(window, "0.5");
                Assert.That(settings.wheelRadius, Is.EqualTo(0.5f));
            });
        }

        [Test]
        public void 元のモデルがなければ使えない半径の診断は欄のある手順2へ移る()
        {
            _settings.wheelRadius = -1f;
            Assert.That(Navigation.Collect(_settings).Single().Step, Is.EqualTo(Step.Model));

            _settings.modelPrefab = null;

            Assert.That(Navigation.Collect(_settings).Single(entry => entry.Diagnostic.Field == "wheelRadius").Step, Is.EqualTo(Step.Drive));
        }

        [TestCase("mass")]
        [TestCase("modelRotation")]
        [TestCase("outputPrefabPath")]
        [TestCase("body")]
        [TestCase("leftWheels[1]")]
        [TestCase("turrets[0].barrel")]
        [TestCase("leftTrackTarget")]
        public void 行へ移ると欄にフォーカスし次に別の行へ移ればそちらへ移る(string row)
        {
            WithShownWindow(_settings, window =>
            {
                foreach (string target in new[] { row, "maxHealth" })
                {
                    Assert.That(window.GoTo(target), Is.True);
                    Draw(window);
                    Draw(window);
                    Assert.That(window.FocusedRow, Is.EqualTo(target));
                }
            });
        }

        [Test]
        public void 入力欄のない見出しと一覧の行へ移ったときは印だけを付ける()
        {
            _settings.driveType = YakimaTankDriveType.TrackDirect;
            WithShownWindow(_settings, window =>
            {
                window.GoTo("mass");
                Draw(window);
                window.GoTo("leftWheels");
                Draw(window);

                Assert.That(window.Marked, Is.EqualTo("leftWheels"));
                Assert.That(window.FocusedRow, Is.Empty);

                window.GoTo("mass");
                Draw(window);
                window.GoTo(window.Diagnostics[0], window.Diagnostics[0].Places[0]);
                Draw(window);

                Assert.That(window.Marked, Is.EqualTo("list:driveType"));
                Assert.That(window.FocusedRow, Is.Empty);
            });
        }

        [TestCase(Step.Model, "wheelRadius")]
        [TestCase(Step.Model, "body")]
        [TestCase(Step.Model, "leftWheels[1]")]
        [TestCase(Step.Drive, "mass")]
        [TestCase(Step.Drive, "centerOfMassOffset")]
        public void 項目の名前を押すと欄にフォーカスする(object step, string row)
        {
            WithShownWindow(_settings, window =>
            {
                window.GoTo((Step)step == Step.Model ? "modelPrefab" : "driveTorque");
                Draw(window);
                Draw(window);
                Assert.That(window.FocusedRow, Is.Not.EqualTo(row), "前提");

                Vector2 label = window.PointOf(row, true);
                Press(window, label);
                Assert.That(window.FocusedRow, Is.EqualTo(row));
                if (row == "wheelRadius" || row == "mass")
                {
                    Type(window, "7");
                    Assert.That(new SerializedObject(_settings).FindProperty(row).floatValue, Is.EqualTo(7f), "続けて入力でき、前の値を置き換える");
                }
            });
        }

        [Test]
        public void 項目の名前を引いて値を動かしたときは文字の入力を始めない([Values] bool back)
        {
            float mass = _settings.mass;
            WithShownWindow(_settings, window =>
            {
                window.GoTo("driveTorque");
                Draw(window);
                Vector2 label = window.PointOf("mass", true);
                Vector2 far = label + Vector2.right * 30f;
                window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = label });
                window.SendEvent(new Event { type = EventType.MouseDrag, mousePosition = far, delta = far - label });
                window.SendEvent(new Event { type = EventType.MouseDrag, mousePosition = far + Vector2.right * 30f, delta = Vector2.right * 30f });
                Draw(window);
                Assert.That(_settings.mass, Is.Not.EqualTo(mass), "名前を引いて値を変えられる");

                window.SendEvent(new Event { type = EventType.MouseUp, mousePosition = back ? label : far });
                Draw(window);
                Assert.That(EditorGUIUtility.editingTextField, Is.False);
            });
        }

        [TestCase(760f)]
        [TestCase(340f)]
        public void 向きや重心の行へ移るか名前を押すとxの欄から入力でき狭い幅でもyとzは変わらない(float width)
        {
            _settings.centerOfMassOffset = new Vector3(1f, 2f, 3f);
            WithShownWindow(_settings, window =>
            {
                window.position = new Rect(20f, 20f, width, 1100f);
                window.GoTo("centerOfMassOffset");
                Draw(window);
                Type(window, "7");
                Assert.That(_settings.centerOfMassOffset, Is.EqualTo(new Vector3(7f, 2f, 3f)));

                window.GoTo("driveTorque");
                Draw(window);
                Draw(window);
                Vector2 label = window.PointOf("centerOfMassOffset", true);
                Press(window, label);
                Type(window, "8");
                Assert.That(_settings.centerOfMassOffset, Is.EqualTo(new Vector3(8f, 2f, 3f)));
            });
        }

        [TestCase("leftExtraWheels[0]", "leftExtraWheels[0]")]
        [TestCase("rightTrackTarget", "rightTrackTarget")]
        [TestCase("armorZones[0].part", "rebind:armorZones[0].part")]
        [TestCase("turrets[1].barrel", "rebind:turrets[1].barrel")]
        public void 任意の欄と画面に出さない旧参照は共通の検証でErrorになり直せる行へ移り画面以外の生成も書かずに止まる(string field, string row)
        {
            GameObject old = _workspace.CreateModel("OldTank", withEffectParts: true);
            switch (field)
            {
                case "leftExtraWheels[0]":
                    _settings.leftExtraWheels = new[] { old.transform.Find("LeftExtra").GetChild(0) };
                    break;
                case "rightTrackTarget":
                    _settings.rightTrackTarget = old.transform.Find(TestWorkspace.RightTrackPath).GetComponent<SkinnedMeshRenderer>();
                    break;
                case "armorZones[0].part":
                    _settings.armorZones = new[] { new YakimaTankArmorZone { part = old.transform.Find("Hull") } };
                    break;
                default:
                    _settings.turrets = new[]
                    {
                        _settings.turrets[0],
                        new YakimaTankTurretEntry { turret = _settings.turrets[0].turret, barrel = old.transform.Find(TestWorkspace.BarrelPath) }
                    };
                    break;
            }

            string path = TestWorkspace.Save(_settings);
            string file = TestWorkspace.Hash(path);

            SetupDiagnostic error = YakimaTankSetupValidator.Validate(_settings).Single(d => d.Reason == SetupDiagnosticReason.OldReference);
            Assert.That(error.Severity, Is.EqualTo(SetupSeverity.Error));
            Assert.That(error.Field, Is.EqualTo(field));
            YakimaTankDiagnosticEntry entry = Navigation.Collect(_settings).Single(item => item.Diagnostic.Reason == SetupDiagnosticReason.OldReference);
            Assert.That(entry.Step, Is.EqualTo(Step.Model));
            Assert.That(entry.Rows, Is.EqualTo(new[] { row }));

            SetupResult result = YakimaTankSetupService.Generate(_settings);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Diagnostics.Select(d => d.Field), Does.Contain(field));
            AssertNotGenerated(path, file);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void 必須の欄の旧参照は1件だけのErrorにする(bool wheel)
        {
            GameObject old = _workspace.CreateModel("OldTank");
            if (wheel)
            {
                _settings.leftWheels[1] = old.transform.Find("Left").GetChild(1);
            }
            else
            {
                _settings.body = old.transform.Find("Hull");
            }

            Assert.That(Navigation.Collect(_settings).Single().Rows, Is.EqualTo(new[] { wheel ? "leftWheels[1]" : "body" }));
        }

        [TestCase("パス切れ")]
        [TestCase("シェイプ切れ")]
        [TestCase("モデルの外")]
        [TestCase("対象との不一致")]
        [TestCase("左右で同じ値")]
        public void 使えない履帯のクリップは生成の前に手順6のWarningになり生成の結果と同じ側に出る(string kind)
        {
            EditorCurveBinding leftShape = TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, TestWorkspace.LeftTrackShape);
            EditorCurveBinding rightShape = TestWorkspace.TrackShape(TestWorkspace.GeneratedRightTrackPath, TestWorkspace.RightTrackShape);
            _settings.rightTrackClip = _workspace.CreateTrackClip("Right", 1f, rightShape);
            string[] expected = { "leftTrackClip" };
            switch (kind)
            {
                case "パス切れ":
                    _settings.leftTrackClip = _workspace.CreateTrackClip("Left", 1f, TestWorkspace.TrackShape("Model/NoSuchTrack", TestWorkspace.LeftTrackShape));
                    break;
                case "シェイプ切れ":
                    _settings.leftTrackClip = _workspace.CreateTrackClip("Left", 1f, TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, "NoSuchShape"));
                    break;
                case "モデルの外":
                    _settings.leftTrackClip = _workspace.CreateTrackClip("Left", 1f, TestWorkspace.TrackShape(YakimaTankSetupService.EffectsName, TestWorkspace.LeftTrackShape));
                    break;
                case "対象との不一致":
                    _settings.leftTrackClip = _workspace.CreateTrackClip("Left", 1f, leftShape);
                    _settings.leftTrackTarget = _model.transform.Find(TestWorkspace.RightTrackPath).GetComponent<SkinnedMeshRenderer>();
                    break;
                default:
                    _settings.leftTrackClip = _workspace.CreateTrackClip("Left", 1f, rightShape);
                    expected = new[] { "leftTrackClip", "rightTrackClip" };
                    break;
            }

            IReadOnlyList<YakimaTankDiagnosticEntry> entries = Navigation.Collect(_settings);

            Assert.That(entries.Select(entry => entry.Diagnostic.Field), Is.EqualTo(expected));
            Assert.That(entries.Select(entry => entry.IsError), Is.All.False);
            Assert.That(entries.Select(entry => entry.Step), Is.All.EqualTo(Step.Effects));
            Assert.That(entries[0].Places.Select(place => place.Field), Is.EqualTo(new[] { "leftTrackClip", "leftTrackTarget" }), "手順 1 の対象へも移れる");

            SetupResult result = YakimaTankSetupService.Generate(_settings);
            Assert.That(result.Succeeded, Is.True, result.Error);
            Assert.That(result.Diagnostics.Select(d => (d.Severity, d.Field)), Is.EqualTo(entries.Select(entry => (entry.Diagnostic.Severity, entry.Diagnostic.Field))));
            if (kind != "モデルの外")
            {
                Assert.That(result.Diagnostics.Select(d => d.Message), Is.EqualTo(entries.Select(entry => entry.Diagnostic.Message)));
            }
        }

        [Test]
        public void 使えるクリップと空のクリップと対象の空は診断を出さない()
        {
            Assert.That(Navigation.Collect(_settings), Is.Empty);
            _settings.leftTrackClip = _workspace.CreateTrackClip("Left", 1f, TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, TestWorkspace.LeftTrackShape));

            Assert.That(Navigation.Collect(_settings), Is.Empty);
        }

        [Test]
        public void 砲身の下にない砲口のErrorから移ると直し方のボタンがあり押したときだけ直りUndoで戻る()
        {
            _model = TestWorkspace.AddSiblingMuzzle(_model);
            Transform gun = _model.transform.Find(TestWorkspace.GunPath);
            Transform tip = _model.transform.Find(TestWorkspace.GunPath + "/Tip");
            _settings.FirstTurret.muzzle = tip;
            string before = EditorJsonUtility.ToJson(_settings);
            string parent = YakimaTankSetupWindow.OfferRow(YakimaTankSetupValidator.BarrelField);
            string clear = YakimaTankSetupWindow.OfferRow(YakimaTankSetupValidator.MuzzleField);
            WithShownWindow(_settings, window =>
            {
                foreach (string button in new[] { parent, clear })
                {
                    window.GoTo(window.Diagnostics.Single(), window.Diagnostics.Single().Places[0]);
                    Draw(window);
                    Draw(window);
                    Assert.That(window.Marked, Is.EqualTo(YakimaTankSetupValidator.MuzzleField));
                    Assert.That(new[] { parent, clear }.Select(window.IsRowVisible), Is.All.True);
                    Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(before), "出すだけでは書かない");

                    Press(window, window.PointOf(button));

                    Assert.That(_settings.FirstTurret.barrel == gun, Is.EqualTo(button == parent));
                    Assert.That(_settings.FirstTurret.muzzle == tip, Is.EqualTo(button == parent));
                    Assert.That(window.CanGenerate, Is.True);
                    Assert.That(new[] { parent, clear }.Select(window.IsRowVisible), Is.All.False, "直した後は残らない");

                    Undo.PerformUndo();
                    Draw(window);
                    Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(before));
                }
            });
        }

        [Test]
        public void 共通の親が砲塔なら砲身にするボタンを出さず砲口を外すボタンだけを出す()
        {
            _model = TestWorkspace.EditModel(_model, root => new GameObject("Tip").transform.SetParent(root.Find(TestWorkspace.TurretPath), false));
            _settings.FirstTurret.muzzle = _model.transform.Find(TestWorkspace.TurretPath + "/Tip");
            WithShownWindow(_settings, window =>
            {
                window.GoTo(YakimaTankSetupValidator.MuzzleField);
                Draw(window);
                Draw(window);

                Assert.That(window.IsRowVisible(YakimaTankSetupWindow.OfferRow(YakimaTankSetupValidator.MuzzleField)), Is.True);
                Assert.That(window.IsRowVisible(YakimaTankSetupWindow.OfferRow(YakimaTankSetupValidator.BarrelField)), Is.False);
            });
        }

        [Test]
        public void 描いた後にモデルの階層が変わると見せた直し方を書かず次の描画で今の直し方に替わる()
        {
            _model = TestWorkspace.AddSiblingMuzzle(_model);
            _settings.FirstTurret.muzzle = _model.transform.Find(TestWorkspace.GunPath + "/Tip");
            string before = EditorJsonUtility.ToJson(_settings);
            WithShownWindow(_settings, window =>
            {
                window.GoTo(YakimaTankSetupValidator.MuzzleField);
                Draw(window);
                Draw(window);
                Vector2 parent = window.PointOf(YakimaTankSetupWindow.OfferRow(YakimaTankSetupValidator.BarrelField));
                TestWorkspace.EditModel(_model, root => root.Find(TestWorkspace.GunPath + "/Tip").SetParent(root.Find(TestWorkspace.TurretPath), false));

                Press(window, parent);

                Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(before));
                Assert.That(window.Messages.Single(), Does.Contain("変わりました"));
                Draw(window);
                Assert.That(window.IsRowVisible(YakimaTankSetupWindow.OfferRow(YakimaTankSetupValidator.BarrelField)), Is.False, "選べなくなったボタンが残っている");
                Assert.That(window.IsRowVisible(YakimaTankSetupWindow.OfferRow(YakimaTankSetupValidator.MuzzleField)), Is.True);
            });
        }

        [Test]
        public void 狭い画面でも値を直すと件数と生成の可否が更新され変わらない描画では検証し直さず設定も変えない()
        {
            _settings.mass = 0f;
            string path = TestWorkspace.Save(_settings);
            string file = TestWorkspace.Hash(path);
            WithWindow(_settings, window =>
            {
                window.ShowPopup();
                window.position = new Rect(0f, 0f, 479f, 700f);
                Assert.That(YakimaTankSetupWindow.IsNarrow(window.position.width), Is.True, "手順をポップアップに畳む幅");
                Draw(window);
                IReadOnlyList<YakimaTankDiagnosticEntry> first = window.Diagnostics;
                Assert.That(first.Select(entry => entry.Diagnostic.Field), Is.EqualTo(new[] { "mass" }));
                Assert.That(window.CanGenerate, Is.False);

                foreach (Step step in Enum.GetValues(typeof(Step)))
                {
                    window.GoTo(YakimaTankFieldLabels.In(step).First().Name);
                    Draw(window);
                }

                Assert.That(window.Diagnostics, Is.SameAs(first));
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                Assert.That(TestWorkspace.Hash(path), Is.EqualTo(file));

                window.GoTo(first[0], first[0].Places[0]);
                Assert.That(StepOf(window), Is.EqualTo(Step.Drive));
                Assert.That(window.Marked, Is.EqualTo("mass"));

                Undo.RecordObject(_settings, "mass");
                _settings.mass = 1000f;
                Undo.FlushUndoRecordObjects();
                Draw(window);
                Assert.That(window.Diagnostics, Is.Empty);
                Assert.That(window.CanGenerate, Is.True);

                Undo.PerformUndo();
                Draw(window);
                Assert.That(window.Diagnostics.Count, Is.EqualTo(1), "Undo の後も検証し直す");

                Settings other = _workspace.CreateSettings(_model, "Other");
                Select(window, other);
                Draw(window);
                Assert.That(window.Diagnostics, Is.Empty, "設定を選び直した");
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public void 設定の値が同じでもウィンドウに戻るかアセットが変わると検証し直す(bool focus)
        {
            WithWindow(_settings, window =>
            {
                window.ShowPopup();
                Draw(window);
                Assert.That(window.CanGenerate, Is.True);

                YakimaTankSetupValidator.LayerLookupForTests = name => -1;
                if (focus)
                {
                    window.OnFocus();
                }
                else
                {
                    window.OnProjectChange();
                }

                Draw(window);
                Assert.That(window.Diagnostics.Count, Is.EqualTo(1));
                Assert.That(window.CanGenerate, Is.False);
            });
        }

        [Test]
        public void 描いた後に外からErrorになっても生成は設定を保存せずPrefabを作らない()
        {
            string path = TestWorkspace.Save(_settings);
            string file = TestWorkspace.Hash(path);
            WithWindow(_settings, window =>
            {
                window.ShowPopup();
                Draw(window);
                Assert.That(window.CanGenerate, Is.True);
                _settings.mass = 0f;
                EditorUtility.SetDirty(_settings);

                window.Generate();

                Assert.That(window.Messages.Single(), Does.StartWith("Error 生成").And.Contain("設定は保存していません"));
            });

            Assert.That(EditorUtility.IsDirty(_settings), Is.True);
            AssertNotGenerated(path, file);
        }

        private void AssertNotGenerated(string path, string file)
        {
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(file), "設定を保存していない");
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath) == null, Is.True, "Prefab を作っていない");
        }

        private static void Draw(YakimaTankSetupWindow window)
        {
            window.SendEvent(new Event { type = EventType.Layout });
            window.SendEvent(new Event { type = EventType.Repaint });
        }

        private static void Press(YakimaTankSetupWindow window, Vector2 point)
        {
            window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = point });
            window.SendEvent(new Event { type = EventType.MouseUp, mousePosition = point });
            Draw(window);
        }

        /// <summary>フォーカスのある欄に、キーボードから 1 文字ずつ入れる。</summary>
        private static void Type(YakimaTankSetupWindow window, string text)
        {
            foreach (char character in text)
            {
                window.SendEvent(new Event { type = EventType.KeyDown, character = character });
                Draw(window);
            }
        }

        private static void WithShownWindow(Settings settings, Action<YakimaTankSetupWindow> use)
        {
            WithWindow(settings, window =>
            {
                window.ShowPopup();
                window.position = new Rect(20f, 20f, 760f, 1100f);
                window.Focus();
                try
                {
                    Draw(window);
                    use(window);
                }
                finally
                {
                    GUIUtility.keyboardControl = 0;
                    EditorGUIUtility.editingTextField = false;
                    window.Close();
                }
            });
        }

        private static Step StepOf(YakimaTankSetupWindow window)
        {
            return (Step)new SerializedObject(window).FindProperty("step").intValue;
        }

        private static void Select(YakimaTankSetupWindow window, Settings settings)
        {
            var serialized = new SerializedObject(window);
            serialized.FindProperty("settings").objectReferenceValue = settings;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void WithWindow(Settings settings, Action<YakimaTankSetupWindow> use)
        {
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                Select(window, settings);
                use(window);
            }
            finally
            {
                Object.DestroyImmediate(window);
            }
        }
    }
}
