using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VRC.Udon;
using Basis = Yakimannzyuu.YakimaTank.Editor.YakimaTankSceneBasis;
using Kind = Yakimannzyuu.YakimaTank.Editor.YakimaTankShapeKind;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>Scene の線の形・場所・欄との連動（SUP-OUT-01、Scene プレビューの T07〜T09・T11、X09・X10・X15）。見え方は人が確かめる。</summary>
    public sealed class YakimaTankSceneViewTests
    {
        private const float Tolerance = 1e-3f;
        private const float Tall = 1100f;

        private TestWorkspace _workspace;
        private GameObject _model;
        private Settings _settings;
        private bool _enabled;

        [SetUp]
        public void SetUp()
        {
            _enabled = YakimaTankSetupSceneView.Enabled;
            YakimaTankSetupSceneView.Enabled = true;
            _workspace = new TestWorkspace();

            // モデルのルートの回転と、大きさの違う転輪。補正と範囲の求め方が生成とずれると、位置か半径に出る。
            _model = _workspace.CreateModel(rootRotation: Quaternion.Euler(0f, 90f, 0f), withEffectParts: true);
            TestWorkspace.EditModel(_model, root => TestWorkspace.ResizeWheel(root.Find("Left").GetChild(1), 0.3f));
            _settings = _workspace.CreateSettings(_model);
            _settings.modelRotation = new Vector3(0f, -90f, 0f);
            _settings.leftExtraWheels = TestWorkspace.Children(_model.transform.Find("LeftExtra"));
            _settings.rightExtraWheels = TestWorkspace.Children(_model.transform.Find("RightExtra"));
            _settings.animateRoadWheels = true;
            _settings.seatOffset = new Vector3(0.1f, 0.2f, -0.3f);
            _settings.hasPlacement = true;
            _settings.placementPosition = new Vector3(5f, 1f, -4f);
            _settings.placementRotation = new Vector3(0f, 35f, 0f);
            TestWorkspace.Save(_settings);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            YakimaTankSetupSceneView.Enabled = _enabled;
            yield return TestWorkspace.WaitForDelayCalls();
            TestWorkspace.OpenEmptyScene();
            _workspace.Dispose();
        }

        [TestCase(0f, 1f)]
        [TestCase(0.55f, 1f)]
        [TestCase(0f, 1.25f)]
        public void 線の位置と半径は保存した生成Prefabの部品と一致する(float radius, float scale)
        {
            TestWorkspace.EditModel(_model, root => root.localScale = Vector3.one * scale);
            _settings.wheelRadius = radius;
            Generate();
            Transform root = Prefab().transform;
            YakimaTankVehicleShape shape = Shape();

            WheelCollider[] colliders = root.GetComponentsInChildren<WheelCollider>(true);
            YakimaTankShapeLine[] mounts = Lines(shape, Kind.Mount);
            Assert.That(mounts.Length, Is.EqualTo(6));
            Assert.That(colliders.Length, Is.EqualTo(6));
            foreach (YakimaTankShapeLine mount in mounts)
            {
                WheelCollider collider = colliders.OrderBy(item => Vector3.Distance(item.transform.position, mount.Center)).First();
                Near(mount.Center, collider.transform.TransformPoint(collider.center), mount.Row);
                Assert.That(Lines(shape, Kind.Wheel).Single(line => line.Row == mount.Row).Radius, Is.EqualTo(collider.radius).Within(Tolerance), mount.Row);
            }

            Assert.That(Lines(shape, Kind.Wheel).Select(line => Mathf.RoundToInt(line.Radius / Tolerance)).Distinct().Count(), Is.EqualTo(radius > 0f ? 1 : 2), "前提：自動の半径は輪ごとに違う");
            BoxCollider body = root.Find(YakimaTankSetupService.CollidersName + "/" + YakimaTankSetupService.BodyColliderName).GetComponent<BoxCollider>();
            YakimaTankShapeLine box = Lines(shape, Kind.BodyCollider).Single();
            Near(box.Center, body.transform.TransformPoint(body.center), "車体のコライダーの中心");
            Near(BoundsOf(box).size, Vector3.Scale(body.size, body.transform.lossyScale), "車体のコライダーの大きさ");

            YakimaTankShapeLine seat = Lines(shape, Kind.Seat).Single();
            Near(seat.SeatBase, Named(root, YakimaTankSetupService.SeatAnchorName).position, "座席の自動の位置");
            Near(seat.Center, root.GetComponentInChildren<YakimaTankSeat>(true).transform.position, "座席");
            Near(Lines(shape, Kind.Muzzle).Single().Center, Named(root, YakimaTankSetupService.MuzzleName).position, "砲口");

            UdonBehaviour effects = YakimaTankRuntimeValues.FindBehaviour(Prefab(), typeof(YakimaTankVehicleEffects));
            Assert.That(Lines(shape, Kind.ExtraWheel).Length, Is.EqualTo(3));
            foreach ((string side, string parent, string radii) in new[]
                     {
                         ("left", "LeftExtra", nameof(YakimaTankVehicleEffects.leftExtraWheelRadii)), ("right", "RightExtra", nameof(YakimaTankVehicleEffects.rightExtraWheelRadii))
                     })
            {
                YakimaTankShapeLine[] extras = Lines(shape, Kind.ExtraWheel).Where(line => line.Row.StartsWith(side)).ToArray();
                Assert.That(effects.publicVariables.TryGetVariableValue(radii, out float[] saved), Is.True, radii);
                Assert.That(extras.Select(line => line.Radius), Is.EqualTo(saved).Within(Tolerance), radii);
                Transform[] wheels = TestWorkspace.Children(Named(root, parent));
                for (int index = 0; index < extras.Length; index++)
                {
                    Near(extras[index].Center, wheels[index].position, extras[index].Row);
                }
            }

            // 部位は立方体なので、頂点から求めた箱と比べる。
            foreach ((string row, string part) in new[] { (nameof(Settings.body), "Hull"), (YakimaTankSetupValidator.TurretField, "Turret"), (YakimaTankSetupValidator.BarrelField, "Barrel") })
            {
                Transform placed = Named(root, part);
                Vector3[] corners = placed.GetComponent<MeshFilter>().sharedMesh.vertices.Select(placed.TransformPoint).ToArray();
                var expected = new Bounds(corners[0], Vector3.zero);
                foreach (Vector3 corner in corners)
                {
                    expected.Encapsulate(corner);
                }

                YakimaTankShapeLine line = Lines(shape, Kind.Part).Single(item => item.Row == row);
                Near(line.Center, expected.center, part + " の中心");
                Near(BoundsOf(line).size, expected.size, part + " の大きさ");
            }
        }

        [Test]
        public void 輪の矢印は演出が前進で輪を回す向きと一致する([Values] bool invert, [Values] bool mirrored)
        {
            if (mirrored)
            {
                // 左右を裏返して作ったモデル。輪の位置は変えない。
                TestWorkspace.EditModel(_model, root =>
                {
                    Transform left = root.Find("Left");
                    left.localScale = new Vector3(-1f, 1f, 1f);
                    foreach (Transform wheel in left)
                    {
                        wheel.localPosition = Vector3.Scale(wheel.localPosition, left.localScale);
                    }
                });
            }

            _settings.leftWheelAxis = new Vector3(0.2f, 1f, 0.1f);
            _settings.invertLeftWheels = invert;
            var parts = new YakimaTankPartCandidates(_model, _settings.modelRotation);
            YakimaTankShapeLine[] turns = Lines(new YakimaTankVehicleShape(_settings, parts), Kind.Turn).Where(line => line.Row.StartsWith("left")).ToArray();
            Assert.That(turns.Length, Is.EqualTo(5));
            foreach (YakimaTankShapeLine turn in turns)
            {
                Transform wheel = turn.Part;
                (Vector3 from, Vector3 to) = turn.Segments[0];
                float angle = Vector3.Angle(from - turn.Center, to - turn.Center) * Mathf.Deg2Rad;
                Quaternion turned = YakimaTankVehicleEffects.WheelRotation(wheel.localRotation, _settings.leftWheelAxis, angle, invert);
                Matrix4x4 parent = parts.ToVehicle * wheel.parent.localToWorldMatrix;
                Matrix4x4 rest = parent * Matrix4x4.TRS(wheel.localPosition, wheel.localRotation, Vector3.one);
                Matrix4x4 moved = parent * Matrix4x4.TRS(wheel.localPosition, turned, Vector3.one);
                Near((moved * rest.inverse).MultiplyPoint3x4(from), to, turn.Row);
            }
        }

        [Test]
        public void 仮表示は配置予定の位置に出しシーンのどの車両とも重ねない([Values(0f, 80f, 90f)] float roll)
        {
            const float Size = 4f;
            (Vector3, Quaternion, float) At(float x, float z) => (new Vector3(x, 0f, z), Quaternion.Euler(0f, 0f, roll), 6f);
            Vector3 planned = _settings.placementPosition;
            (Vector3 position, Quaternion rotation) = YakimaTankSetupSceneView.PreviewPose(_settings, Vector3.zero, Size, new[] { At(100f, 0f) });
            Near(position, planned, "重ならなければ配置予定の位置");
            Assert.That(Quaternion.Angle(rotation, Quaternion.Euler(_settings.placementRotation)), Is.LessThan(0.01f));

            (Vector3 Position, Quaternion, float)[] vehicles = { At(100f, 0f), At(planned.x, planned.z), At(planned.x + 7f, planned.z), At(planned.x + 13f, planned.z + 1f) };
            position = YakimaTankSetupSceneView.PreviewPose(_settings, Vector3.zero, Size, vehicles).Position;
            foreach ((Vector3 vehicle, Quaternion _, float size) in vehicles)
            {
                Assert.That(new Vector2(position.x - vehicle.x, position.z - vehicle.z).magnitude, Is.GreaterThanOrEqualTo((Size + size) * 0.5f));
            }
        }

        [Test]
        public void 未選択の車両やほかの設定の車両にも仮表示を重ねない([Values] bool otherSettings)
        {
            GenerateAndPlace();
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                Draw(window);
                Vector3 vehicle = window.Targets.Current.Vehicle.transform.position;
                if (otherSettings)
                {
                    // 出力先を変えると、置いた車両はこの設定の車両でなくなる。
                    _settings.outputPrefabPath = _workspace.Folder + "/NotGenerated.prefab";
                }
                else
                {
                    window.SelectTarget(null);
                }

                Draw(window);
                Assert.That(window.Targets.Current, Is.Null);
                Assert.That(window.SceneLines.Basis, Is.EqualTo(Basis.Preview));
                Assert.That(window.SceneLines.TryGetWorldBounds(out Bounds bounds), Is.True);
                Vector3 offset = bounds.center - vehicle;
                offset.y = 0f;
                Assert.That(offset.magnitude, Is.GreaterThan(4f));
            });
        }

        [Test]
        public void 形に使わない値を変えても形を作り直さず利用者のUndoの履歴も増やさない()
        {
            Vector3 before = _settings.seatOffset;
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                Draw(window);
                int builds = window.ShapeBuilds;
                _settings.engineIdleVolume *= 0.5f;
                Draw(window);
                Assert.That(window.ShapeBuilds, Is.EqualTo(builds), "音量");

                Undo.IncrementCurrentGroup();
                Undo.RecordObject(_settings, "座席のずらし");
                _settings.seatOffset += Vector3.up;
                Undo.FlushUndoRecordObjects();
                Draw(window);
                Assert.That(window.ShapeBuilds, Is.EqualTo(builds + 1), "座席");
                window.SelectRow(nameof(Settings.body));
                Draw(window);
                window.SendEvent(new Event { type = EventType.MouseMove, mousePosition = window.PointOf(YakimaTankSetupValidator.TurretField) });
                Undo.PerformUndo();
                Near(_settings.seatOffset, before, "直前の利用者の変更が 1 回で戻る");
            });
        }

        [Test]
        public void 選んだどの形もSceneビューに最後まで描ける()
        {
            GenerateAndPlace();
            var view = ScriptableObject.CreateInstance<SceneView>();
            try
            {
                view.position = new Rect(20f, 20f, 400f, 300f);
                view.ShowPopup();
                WithWindow(YakimaTankSetupStep.Model, Tall, window =>
                {
                    Draw(window);
                    foreach (string row in new[] { null, nameof(Settings.body), YakimaTankSetupValidator.MuzzleField, "leftWheels[0]", "leftExtraWheels[0]" })
                    {
                        window.SelectRow(row);
                        Draw(window);
                        int drawn = window.SceneLines.Drawn;
                        Assert.That(window.SceneLines.Lines, Is.Not.Empty, row);
                        view.SendEvent(new Event { type = EventType.Layout });
                        view.SendEvent(new Event { type = EventType.Repaint });
                        Assert.That(window.SceneLines.Drawn, Is.GreaterThan(drawn), row);
                    }
                });
            }
            finally
            {
                view.Close();
            }
        }

        [Test]
        public void 一括反映で選択が必要な欄は候補の部位を破線で出す()
        {
            TestWorkspace.EditModel(_model, root =>
            {
                Transform left = root.Find("Left");
                Vector3 position = left.GetChild(1).localPosition;
                position.z = left.GetChild(0).localPosition.z;
                left.GetChild(1).localPosition = position;
            });
            _settings.leftWheels = new Transform[0];
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                var serialized = new SerializedObject(window);
                serialized.FindProperty("bulkSettings").objectReferenceValue = _settings;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Draw(window);
                Assert.That(window.Bulk.Find(nameof(Settings.leftWheels)).State, Is.EqualTo(YakimaTankBulkState.Choose), "前提：1 つに決まらない");
                window.SelectRow("bulk:" + nameof(Settings.leftWheels));
                Draw(window);
                Assert.That(window.SceneLines.Lines, Is.Not.Empty);
                Assert.That(window.SceneLines.Lines.All(line => line.Dashed), Is.True);
                Assert.That(window.SceneLines.Lines.Select(line => line.Shape.Part), Is.SupersetOf(TestWorkspace.Children(_model.transform.Find("Left"))));
                Assert.That(_settings.leftWheels, Is.Empty);
            });
        }

        [Test]
        public void 線を出せない理由が出ても欄の位置はずれない()
        {
            _settings.leftWheels[0] = null;
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                Draw(window);
                Vector2 before = window.PointOf(nameof(Settings.body));
                window.SelectRow("leftWheels[0]");
                Draw(window);
                Draw(window);
                Assert.That(window.SceneProblem, Is.Not.Null);
                Assert.That(window.PointOf(nameof(Settings.body)), Is.EqualTo(before));
            });
        }

        [Test]
        public void 置いた車両の線は車両と砲塔に付いて行きシーンと設定とファイルを変えない()
        {
            Scene scene = GenerateAndPlace();
            string[] files = { AssetDatabase.GetAssetPath(_settings), _settings.outputPrefabPath, scene.path };
            string[] hashes = files.Select(TestWorkspace.Hash).ToArray();
            int dirty = EditorUtility.GetDirtyCount(_settings);
            int objects = scene.GetRootGameObjects().Sum(root => root.GetComponentsInChildren<Transform>(true).Length);
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                Draw(window);
                YakimaTankSetupSceneView view = window.SceneLines;
                Assert.That(view.Basis, Is.EqualTo(Basis.Vehicle), window.SceneStatus);
                Assert.That(window.SceneStatus, Does.Contain("配置車"));
                Assert.That(view.Lines, Is.Not.Empty);
                Assert.That(view.Lines.Any(line => line.Strong), Is.False, "選ぶ前は控えめに出す");
                Transform vehicle = window.Targets.Current.Vehicle.transform;
                foreach (YakimaTankShapeLine line in Shape().Lines)
                {
                    Assert.That(view.TryGetMatrix(line, out Matrix4x4 matrix), Is.True, line.Label);
                    Near(matrix.MultiplyPoint3x4(line.Center), vehicle.TransformPoint(line.Center), line.Label);
                }

                // 描画が誤って Undo に記録しても、確定するまではシーンの変更に出ない。
                Undo.FlushUndoRecordObjects();
                Assert.That(scene.isDirty, Is.False);
                Assert.That(EditorUtility.GetDirtyCount(_settings), Is.EqualTo(dirty));
                Assert.That(files.Select(TestWorkspace.Hash), Is.EqualTo(hashes));
                Assert.That(scene.GetRootGameObjects().Sum(root => root.GetComponentsInChildren<Transform>(true).Length), Is.EqualTo(objects), "描画用の物を足さない");

                vehicle.position += new Vector3(3f, 0f, 2f);
                Named(vehicle, "Turret").Rotate(0f, 40f, 0f, Space.World);
                YakimaTankShapeLine muzzle = Lines(Shape(), Kind.Muzzle).Single();
                Assert.That(view.TryGetMatrix(muzzle, out Matrix4x4 moved), Is.True);
                Near(moved.MultiplyPoint3x4(muzzle.Center), Named(vehicle, YakimaTankSetupService.MuzzleName).position, "回した砲塔の砲口");
                YakimaTankShapeLine seat = Lines(Shape(), Kind.Seat).Single();
                Assert.That(view.TryGetMatrix(seat, out moved), Is.True);
                Transform anchor = Named(vehicle, YakimaTankSetupService.SeatAnchorName);
                Near(moved.MultiplyPoint3x4(seat.Center), anchor.position + anchor.rotation * _settings.seatOffset, "回した砲塔の座席");
            });
        }

        [Test]
        public void 照合未確認か生成後にモデルか設定が変わったら旧い車両に描かず離れた仮表示にして生成で戻る([Values("record", "model", "settings")] string change)
        {
            GenerateAndPlace();
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                Draw(window);
                Assert.That(window.SceneLines.Basis, Is.EqualTo(Basis.Vehicle));
                Vector3 vehicle = window.Targets.Current.Vehicle.transform.position;
                switch (change)
                {
                    case "record":
                        File.Delete(YakimaTankOutputRecord.PathFor(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings))));
                        break;
                    case "model":
                        TestWorkspace.EditModel(_model, root => TestWorkspace.ResizeWheel(root.Find("Left").GetChild(0), 0.5f));
                        break;
                    default:
                        _settings.suspensionDistance += 0.05f;
                        EditorUtility.SetDirty(_settings);
                        break;
                }

                window.OnProjectChange();
                Draw(window);
                Assert.That(window.Output.State, Is.EqualTo(change == "record" ? YakimaTankOutputState.Unverified : YakimaTankOutputState.Outdated));
                Assert.That(window.SceneLines.Basis, Is.EqualTo(Basis.Preview));
                Assert.That(window.SceneStatus, Does.Contain("仮表示"));
                Assert.That(window.Targets.Current, Is.Not.Null, "対象の選択は変えない");
                Assert.That(window.SceneLines.TryGetWorldBounds(out Bounds bounds), Is.True);
                Vector3 offset = bounds.center - vehicle;
                offset.y = 0f;
                Assert.That(offset.magnitude, Is.GreaterThan(4f), "配置車に重ねない");

                window.Generate();
                Assert.That(window.Messages, Has.Some.StartsWith("車両：生成しました"), string.Join("\n", window.Messages));
                Draw(window);
                Assert.That(window.SceneLines.Basis, Is.EqualTo(Basis.Vehicle), "生成し直すと配置車に戻る");
            });
        }

        [Test]
        public void 選んだ欄に合わせて転輪から座席へ変わり音量では消えて砲口で出る()
        {
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                Draw(window);
                window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = window.PointOf("leftWheels[1]") });
                window.SendEvent(new Event { type = EventType.MouseUp, mousePosition = window.PointOf("leftWheels[1]") });
                Draw(window);
                Assert.That(window.SceneLines.Lines.Select(line => line.Shape.Kind), Is.EqualTo(Enumerable.Repeat(Kind.Wheel, 3)), "同じ列を一緒に出す");
                Assert.That(window.SceneLines.Lines.Single(line => line.Strong).Shape.Row, Is.EqualTo("leftWheels[1]"));

                Assert.That(KindsAt(window, nameof(Settings.seatOffset)), Is.EqualTo(new[] { Kind.Seat }));
                Assert.That(KindsAt(window, nameof(Settings.engineIdleVolume)), Is.Empty);
                Assert.That(KindsAt(window, YakimaTankSetupValidator.MuzzleField), Is.EqualTo(new[] { Kind.Muzzle }));
                Assert.That(KindsAt(window, nameof(Settings.mass)), Is.Empty);
                Assert.That(KindsAt(window, nameof(Settings.invertRightWheels)), Is.All.EqualTo(Kind.Turn));
                Assert.That(window.SceneLines.Lines.Count, Is.EqualTo(4), "右の輪だけ");
            });
        }

        [Test]
        public void マウスを載せた欄を優先し外れたら選んだ欄へ戻る()
        {
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                Draw(window);
                window.SelectRow(nameof(Settings.body));
                Draw(window);
                Assert.That(window.SceneLines.Lines.Single().Shape.Row, Is.EqualTo(nameof(Settings.body)));
                window.SendEvent(new Event { type = EventType.Layout });
                window.SendEvent(new Event { type = EventType.MouseMove, mousePosition = window.PointOf(YakimaTankSetupValidator.TurretField) });
                Assert.That(window.SceneLines.Lines.Single().Shape.Row, Is.EqualTo(YakimaTankSetupValidator.TurretField));
                window.SendEvent(new Event { type = EventType.MouseMove, mousePosition = Vector2.one });
                Assert.That(window.SceneLines.Lines.Single().Shape.Row, Is.EqualTo(nameof(Settings.body)));
            });
        }

        [Test]
        public void 選んだ欄がスクロールで見えなくなると強調が消え戻すと選択が復帰する()
        {
            WithWindow(YakimaTankSetupStep.Model, 480f, window =>
            {
                window.GoTo("leftWheels[0]");
                Draw(window);
                Draw(window);
                float y = Scroll(window);
                Assert.That(window.SceneLines.Lines.Single(line => line.Strong).Shape.Row, Is.EqualTo("leftWheels[0]"));

                Scroll(window, 10000f);
                Assert.That(window.IsRowVisible("leftWheels[0]"), Is.False, "前提：画面の外");
                Assert.That(window.SceneLines.Lines.Any(line => line.Strong || line.Shape.Row.StartsWith("leftWheels")), Is.False);

                Scroll(window, y);
                Assert.That(window.SceneLines.Lines.Single(line => line.Strong).Shape.Row, Is.EqualTo("leftWheels[0]"));
            });
        }

        [Test]
        public void 確かめている部位は設定を変えずに破線で出る()
        {
            Transform hull = _settings.body;
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                Draw(window);
                window.OpenCheck(nameof(Settings.body), _settings.turrets[0].turret);
                Draw(window);
                YakimaTankSceneLine candidate = window.SceneLines.Lines.Single(line => line.Dashed);
                Assert.That(candidate.Shape.Part, Is.SameAs(_settings.turrets[0].turret));
                Assert.That(window.SceneLines.Lines.Single(line => !line.Dashed).Shape.Part, Is.SameAs(hull), "今の割り当ては実線");
                Assert.That(_settings.body, Is.SameAs(hull));
            });
        }

        [Test]
        public void 共通の親を砲身にするボタンにマウスを載せるとその部位だけが破線で出る()
        {
            _model = TestWorkspace.AddSiblingMuzzle(_model);
            _settings.FirstTurret.muzzle = _model.transform.Find(TestWorkspace.GunPath + "/Tip");
            Transform gun = _model.transform.Find(TestWorkspace.GunPath);
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                window.GoTo(YakimaTankSetupValidator.MuzzleField);
                Draw(window);
                Draw(window);
                window.SendEvent(new Event { type = EventType.Layout });
                window.SendEvent(new Event { type = EventType.MouseMove, mousePosition = window.PointOf(YakimaTankSetupWindow.OfferRow(YakimaTankSetupValidator.BarrelField)) });
                Assert.That(window.SceneLines.Lines.Single().Dashed, Is.True);
                Assert.That(window.SceneLines.Lines.Single().Shape.Part == gun, Is.True);

                window.SendEvent(new Event { type = EventType.MouseMove, mousePosition = window.PointOf(YakimaTankSetupWindow.OfferRow(YakimaTankSetupValidator.MuzzleField)) });
                Assert.That(window.SceneLines.Lines.Any(line => line.Dashed), Is.False, "砲口を外すボタンには、入れる部位がない");
            });
        }

        [Test]
        public void 線を消しても対象は変わらず描き直しだけでは調べ直しも作り直しも登録もしない()
        {
            GenerateAndPlace();
            int listeners = Listeners();
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                Draw(window);
                UdonBehaviour vehicle = window.Targets.Current.Vehicle;
                (int, int, int) before = (window.Targets.Scans, window.ShapeBuilds, Listeners());
                IReadOnlyList<YakimaTankSceneLine> lines = window.SceneLines.Lines;
                for (int count = 0; count < 5; count++)
                {
                    Draw(window);
                }

                Assert.That((window.Targets.Scans, window.ShapeBuilds, Listeners()), Is.EqualTo(before));
                Assert.That(window.SceneLines.Lines, Is.SameAs(lines), "同じ線を入れ替えない");

                YakimaTankSetupSceneView.Enabled = false;
                Draw(window);
                Assert.That(window.SceneLines.Lines, Is.Empty);
                Assert.That(window.Targets.Current.Vehicle, Is.SameAs(vehicle));
                YakimaTankSetupSceneView.Enabled = true;
                Draw(window);
                Assert.That(window.SceneLines.Lines, Is.Not.Empty);
                Assert.That(window.Targets.Current.Vehicle, Is.SameAs(vehicle));
            });
            Assert.That(Listeners(), Is.EqualTo(listeners), "閉じたら登録を外す");
        }

        [Test]
        public void 選んだ車両が消えたら旧い位置に描かず未選択の仮表示にする()
        {
            GenerateAndPlace();
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                Draw(window);
                Object.DestroyImmediate(window.Targets.Current.Vehicle.gameObject);
                Assert.That(window.SceneLines.TryGetWorldBounds(out _), Is.False, "描き直す前も旧い位置に描かない");
                Draw(window);
                Assert.That(window.Targets.Current, Is.Null);
                Assert.That(window.SceneLines.Basis, Is.EqualTo(Basis.Preview));
            });
        }

        [Test]
        public void Playを抜けた後に画面を描く前に選んだ車両が消えても番号を継いだ車両へ移さない()
        {
            Scene scene = GenerateAndPlace();
            UdonBehaviour[] same = Enumerable.Range(0, 3)
                .Select(_ => YakimaTankRuntimeValues.FindVehicle((GameObject)PrefabUtility.InstantiatePrefab(Prefab(), scene))).ToArray();
            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                Draw(window);
                window.SelectTarget(same[0]);
                Draw(window);
                string key = window.Targets.Current.Key;
                window.OnPlayModeChanged(PlayModeStateChange.EnteredEditMode);
                Object.DestroyImmediate(same[0].gameObject);
                Draw(window);
                Assert.That(window.Targets.All.Single(target => target.Vehicle == same[1]).Key, Is.EqualTo(key), "前提：消えた車両のパスを、残った車両が継ぐ");
                Assert.That(window.Targets.Current, Is.Null);
            });
        }

        [Test]
        public void 最後に操作した画面だけが線を描き閉じたら残った画面が引き継ぐ()
        {
            WithWindow(YakimaTankSetupStep.Model, Tall, first =>
            {
                WithWindow(YakimaTankSetupStep.Model, Tall, second =>
                {
                    Assert.That((first.DrawsScene, second.DrawsScene), Is.EqualTo((false, true)));
                    first.OnFocus();
                    Assert.That((first.DrawsScene, second.DrawsScene), Is.EqualTo((true, false)));
                    second.OnFocus();
                });
                Assert.That(first.DrawsScene, Is.True);
            });
        }

        [Test]
        public void 配置予定がなければ最初の注視点に固定しSceneの視点を動かしても付いて行かない()
        {
            _settings.hasPlacement = false;
            SceneView created = SceneView.sceneViews.Count == 0 ? ScriptableObject.CreateInstance<SceneView>() : null;
            var view = (SceneView)SceneView.sceneViews[0];
            Vector3 pivot = view.pivot;
            try
            {
                WithWindow(YakimaTankSetupStep.Model, Tall, window =>
                {
                    Draw(window);
                    Assert.That(window.SceneLines.TryGetWorldBounds(out Bounds before), Is.True);
                    view.pivot = pivot + new Vector3(30f, 0f, 0f);
                    Draw(window);
                    Assert.That(window.SceneLines.TryGetWorldBounds(out Bounds after), Is.True);
                    Near(after.center, before.center, "仮の基準");
                });
            }
            finally
            {
                view.pivot = pivot;
                if (created != null)
                {
                    Object.DestroyImmediate(created);
                }
            }
        }

        [Test]
        public void 前のモデルの部位と使えない数値では線を出さず理由を出す()
        {
            GameObject other = _workspace.CreateModel("OtherTank");
            _settings.body = other.transform.Find("Hull");
            _settings.leftWheels[0] = null;
            _settings.seatOffset = new Vector3(float.NaN, 0f, 0f);
            _settings.rightWheelAxis = Vector3.zero;
            YakimaTankVehicleShape shape = Shape();
            foreach (string row in new[] { nameof(Settings.body), "leftWheels[0]", nameof(Settings.seatOffset), nameof(Settings.rightWheelAxis) })
            {
                Assert.That(shape.ProblemOf(row), Is.Not.Null, row);
                Assert.That(shape.LinesFor(row).Where(line => line.Row == row), Is.Empty, row);
            }

            Assert.That(Lines(shape, Kind.BodyCollider), Is.Empty, "一部の輪だけで車体の箱を作らない");
            _settings.wheelRadius = float.PositiveInfinity;
            Assert.That(Lines(Shape(), Kind.Wheel), Is.Empty);
            Assert.That(Shape().ProblemOf(nameof(Settings.wheelRadius)), Does.Contain("入力を確認"));

            WithWindow(YakimaTankSetupStep.Model, Tall, window =>
            {
                window.GoTo(nameof(Settings.body));
                Draw(window);
                Draw(window);
                Assert.That(window.SceneProblem, Does.Contain("今のモデルにない部位"));
            });
            WithWindow(YakimaTankSetupStep.Drive, Tall, window =>
            {
                Draw(window);
                Assert.That(window.SceneLines.Basis, Is.EqualTo(Basis.Preview), "前提：使える補正では線がある");
                _settings.modelRotation = new Vector3(float.NaN, 0f, 0f);
                Draw(window);
                Assert.That(window.SceneLines.Basis, Is.EqualTo(Basis.None));
                Assert.That(window.SceneLines.Lines, Is.Empty);
                Assert.That(window.SceneStatus, Does.Contain("入力を確認"));
            });
        }

        private void Generate()
        {
            SetupResult generated = YakimaTankSetupService.Generate(_settings);
            Assert.That(generated.Succeeded, Is.True, generated.Error);
        }

        private Scene GenerateAndPlace()
        {
            Generate();
            Scene scene = TestWorkspace.OpenEmptyScene();
            PlacementResult placed = YakimaTankScenePlacement.Place(_settings, scene);
            Assert.That(placed.Succeeded, Is.True, placed.Error);

            // 確定を Unity に任せると、配置の Undo の記録が保存の後に確定し、描画がシーンを変えたように見えることがある。
            Undo.FlushUndoRecordObjects();
            Assert.That(EditorSceneManager.SaveScene(scene, _workspace.Folder + "/SceneView.unity"), Is.True);
            return scene;
        }

        private GameObject Prefab()
        {
            return AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
        }

        private YakimaTankVehicleShape Shape()
        {
            return new YakimaTankVehicleShape(_settings, new YakimaTankPartCandidates(_model, _settings.modelRotation));
        }

        private static YakimaTankShapeLine[] Lines(YakimaTankVehicleShape shape, Kind kind)
        {
            return shape.Lines.Where(line => line.Kind == kind).ToArray();
        }

        private static Transform Named(Transform root, string name)
        {
            return root.GetComponentsInChildren<Transform>(true).Single(item => item.name == name);
        }

        private static Bounds BoundsOf(YakimaTankShapeLine line)
        {
            var bounds = new Bounds(line.Center, Vector3.zero);
            foreach ((Vector3 from, Vector3 to) in line.Segments)
            {
                bounds.Encapsulate(from);
                bounds.Encapsulate(to);
            }

            return bounds;
        }

        private static void Near(Vector3 actual, Vector3 expected, string message)
        {
            Assert.That(Vector3.Distance(actual, expected), Is.LessThan(Tolerance), $"{message}：{actual.ToString("F4")} / {expected.ToString("F4")}");
        }

        private static Kind[] KindsAt(YakimaTankSetupWindow window, string row)
        {
            Assert.That(window.GoTo(row), Is.True);
            Draw(window);
            Draw(window);
            Assert.That(window.IsRowVisible(row), Is.True, row + " が見えていない（判定にならない）");
            return window.SceneLines.Lines.Select(line => line.Shape.Kind).ToArray();
        }

        private static int Listeners()
        {
            FieldInfo field = typeof(SceneView).GetField("duringSceneGui", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "登録の数を調べられない（判定にならない）");
            return ((Delegate)field.GetValue(null))?.GetInvocationList().Length ?? 0;
        }

        private static float Scroll(YakimaTankSetupWindow window)
        {
            return new SerializedObject(window).FindProperty("scroll").vector2Value.y;
        }

        private static void Scroll(YakimaTankSetupWindow window, float y)
        {
            var serialized = new SerializedObject(window);
            serialized.FindProperty("scroll").vector2Value = new Vector2(0f, y);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Draw(window);
            Draw(window);
        }

        private static void Draw(YakimaTankSetupWindow window)
        {
            window.SendEvent(new Event { type = EventType.Layout });
            window.SendEvent(new Event { type = EventType.Repaint });
        }

        private void WithWindow(YakimaTankSetupStep step, float height, Action<YakimaTankSetupWindow> use)
        {
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                var serialized = new SerializedObject(window);
                serialized.FindProperty("settings").objectReferenceValue = _settings;
                serialized.FindProperty("step").intValue = (int)step;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                window.position = new Rect(20f, 20f, 760f, height);
                window.ShowPopup();
                use(window);
            }
            finally
            {
                // DestroyImmediate では入れ物が残り、消した画面がこの後の設定の変更まで描き続ける。
                window.Close();
            }
        }
    }
}
