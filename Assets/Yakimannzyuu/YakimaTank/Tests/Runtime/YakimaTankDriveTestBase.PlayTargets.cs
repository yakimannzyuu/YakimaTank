using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;
using Yakimannzyuu.YakimaTank.Editor.Tests;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>セットアップ画面の、Play 中の対象の車両（SUP-PLY-01）。シーンの中での探し方と選び方は EditMode で確かめる。</summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        [UnityTest]
        public IEnumerator 画面から出し直すと置き換わった車両が対象になり消えたらほかの車両へ移さない()
        {
            yield return Place();
            _other = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + new Vector3(30f, 0f, 0f), Quaternion.identity);
            yield return WaitReady(YakimaTankRuntimeValues.FindVehicle(_other));
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                var serialized = new SerializedObject(window);
                serialized.FindProperty("settings").objectReferenceValue = _settings;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                window.ShowPopup();
                window.SelectTarget(_vehicle);
                DrawWindow(window);
                Assert.That(window.Targets.All.Count, Is.EqualTo(2), "同じ名前の 2 台が一覧にない（判定にならない）");
                Assert.That(window.Targets.Current.Vehicle, Is.SameAs(_vehicle));

                // Play 中のスクリプトの再読込では、シリアライズされた値だけが残る。
                UdonBehaviour other = YakimaTankRuntimeValues.FindVehicle(_other);
                foreach (UdonBehaviour selected in new[] { other, null, _vehicle })
                {
                    window.SelectTarget(selected);
                    DrawWindow(window);
                    window.Targets.Remember();
                    var reloaded = JsonUtility.FromJson<YakimaTankPlayTargets>(JsonUtility.ToJson(window.Targets));
                    reloaded.Refresh(_settings, 0);
                    Assert.That(reloaded.All.Count, Is.EqualTo(2));
                    Assert.That(reloaded.Current?.Vehicle, Is.SameAs(selected), "再読込の後の選択");
                }

                UdonBehaviour before = _vehicle;
                window.Respawn();
                Assert.That(window.Messages, Has.Some.StartsWith("出し直しました"), string.Join("\n", window.Messages));
                yield return PhysicsSeconds(0.5f);
                DrawWindow(window);
                Assert.That(before == null, Is.True, "前の車両が残っている（判定にならない）");
                Assert.That(window.Targets.Current, Is.Not.Null, window.SceneStatus);
                _vehicle = window.Targets.Current.Vehicle;
                _vehicleRoot = _vehicle.gameObject;
                Assert.That(_vehicleRoot, Is.Not.SameAs(_other));

                // 動いたまま消すと、積まれた送信が消えた Udon に触れる（RestoreTimingAfterSession と同じ）。
                _vehicleRoot.SetActive(false);
                yield return new WaitForSecondsRealtime(0.2f);
                Object.Destroy(_vehicleRoot);
                yield return null;
                DrawWindow(window);
                Assert.That(window.Targets.Current, Is.Null, "ほかの車両へ移した");
                Assert.That(window.Targets.All.Count, Is.EqualTo(1));

                float mass = _other.GetComponent<Rigidbody>().mass;
                window.WorkingValues.mass = mass + 100f;
                window.Reapply();
                Assert.That(window.Messages.Single(), Does.StartWith("Error 再適用しませんでした"));
                window.Respawn();
                Assert.That(window.Messages.Single(), Does.StartWith("Error 出し直しませんでした"));
                yield return null;
                Assert.That(Vehicles(), Is.EqualTo(new[] { other }), "消えた後の操作で車両が増えたか消えた");
                Assert.That(_other.GetComponent<Rigidbody>().mass, Is.EqualTo(mass), "消えた後の操作が、残った車両に書いた");
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator 作業値の座席は破線で今の座席は実線で出て再適用で一致し設定が変わっても車両に付いたままになる()
        {
            yield return Place();
            Vector3 saved = _settings.seatOffset;
            float suspension = _settings.suspensionDistance;
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                var serialized = new SerializedObject(window);
                serialized.FindProperty("settings").objectReferenceValue = _settings;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                window.position = new Rect(20f, 20f, 760f, 1100f);
                window.ShowPopup();
                window.SelectTarget(_vehicle);
                DrawWindow(window);
                Assert.That(window.Output.State, Is.EqualTo(YakimaTankOutputState.Current), "生成物が今の設定と合わない（判定にならない）");
                Assert.That(window.SceneLines.Basis, Is.EqualTo(YakimaTankSceneBasis.Vehicle), window.SceneStatus);

                window.SelectRow(nameof(YakimaTankSetupSettingsV0_8.seatOffset));
                window.WorkingValues.seatOffset = saved + new Vector3(0f, 0.3f, 0f);
                DrawWindow(window);
                Assert.That(window.IsRowVisible(nameof(YakimaTankSetupSettingsV0_8.seatOffset)), Is.True, "座席の欄が見えていない（判定にならない）");
                YakimaTankSceneLine[] seats = SeatLines(window);
                Assert.That(seats.Length, Is.EqualTo(2));
                Vector3 difference = seats.Single(line => line.Dashed).Shape.Center - seats.Single(line => !line.Dashed).Shape.Center;
                Assert.That(Vector3.Distance(difference, new Vector3(0f, 0.3f, 0f)), Is.LessThan(1e-3f), "破線が作業値、実線が今の車両");

                Assert.That(YakimaTankPlayTuning.ReapplyFor(_settings, _vehicle, window.WorkingValues), Is.Null);
                DrawWindow(window);
                Assert.That(SeatLines(window).Single().Dashed, Is.False, "再適用した後");

                // 「作業値を設定に保存」と同じく、Play の値だけが設定で変わった状態。ファイルには書かない。
                _settings.seatOffset = window.WorkingValues.seatOffset;
                DrawWindow(window);
                Assert.That(window.Output.State, Is.EqualTo(YakimaTankOutputState.Outdated));
                Assert.That(window.SceneLines.Basis, Is.EqualTo(YakimaTankSceneBasis.Vehicle), window.SceneStatus);

                _settings.suspensionDistance = suspension + 0.05f;
                DrawWindow(window);
                Assert.That(window.SceneLines.Basis, Is.EqualTo(YakimaTankSceneBasis.Preview), "Play で動かせない値も変わったら、車両に重ねない");
            }
            finally
            {
                _settings.suspensionDistance = suspension;
                _settings.seatOffset = saved;
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator 不正な作業値では再適用も出し直しも保存も何も変えない()
        {
            yield return Place();
            GameObject root = _vehicleRoot;
            float mass = Body.mass;
            string path = AssetDatabase.GetAssetPath(_settings);
            string file = TestWorkspace.Hash(path);
            var window = OpenPlayWindow();
            try
            {
                window.WorkingValues.mass = mass + 1000f;
                window.WorkingValues.reloadTime = window.WorkingValues.sendInterval;
                DrawWindow(window);
                Assert.That(window.PlayProblem(), Is.Not.Null, "作業値に Error がない（判定にならない）");
                Body.position += Vector3.up * 2f;
                Vector3 position = Body.position;

                window.Reapply();
                Assert.That(window.Messages.Single(), Does.StartWith("Error 再適用しませんでした"));
                window.Respawn();
                Assert.That(window.Messages.Single(), Does.StartWith("Error 出し直しませんでした"));
                window.AskSave();
                Assert.That(window.Messages.Single(), Does.StartWith("Error 作業値を保存しませんでした"));
                Assert.That(window.SavePlan, Is.Null);

                Assert.That(Body.position, Is.EqualTo(position), "車両を最初の位置へ戻した");
                Assert.That(YakimaTankPlayTuning.ReapplyFor(_settings, _vehicle, window.WorkingValues), Is.Not.Null, "画面を通さない再適用でも止まる");
                Assert.That(YakimaTankPlayTuning.RespawnFor(_settings, _vehicle, window.WorkingValues, out _), Is.Not.Null, "画面を通さない出し直しでも止まる");
                yield return null;
                Assert.That(root != null && Vehicles().Length == 1, Is.True, "車両が増えたか消えた");
                Assert.That(Body.mass, Is.EqualTo(mass));
                Assert.That(YakimaTankPlayTuning.AppliedTo(_vehicle), Is.Null);
                Assert.That(TestWorkspace.Hash(path), Is.EqualTo(file));
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator 適用した後に試し直した値を保存しても車両は前の値のままで再適用すると両方が揃う()
        {
            // 設定のファイルに書く試験なので、どの派生クラスでも、テストが作った設定を使う（利用者の設定に書かない）。
            yield return Place(settings: TrackSettings(false));
            float saved = _settings.mass;
            var window = OpenPlayWindow();
            try
            {
                Assert.That(window.PlayRows.Single(row => row.Name == Mass).Applied, Is.Null, "適用の記録は、まだない");
                window.WorkingValues.mass = saved + 100f;
                window.Reapply();
                Assert.That(window.Messages.Single(), Does.StartWith("再適用しました"));
                Assert.That((Body.mass, _settings.mass), Is.EqualTo((saved + 100f, saved)), "再適用は設定に書かない");

                window.WorkingValues.mass = saved + 200f;
                window.AskSave();
                YakimaTankPlayRow row = window.SavePlan.Rows.Single();
                Assert.That((row.Setting, row.Working, row.Applied), Is.EqualTo(((object)saved, (object)(saved + 200f), (object)(saved + 100f))));
                Assert.That(window.ConfirmSave(window.SavePlan), Is.True, string.Join("\n", window.Messages));
                DrawWindow(window);
                Assert.That((Body.mass, _settings.mass), Is.EqualTo((saved + 100f, saved + 200f)), "保存は車両に書かない");
                Assert.That(window.PlayRows.Single(item => item.Name == Mass).Note, Does.Contain("未適用"));

                window.Reapply();
                DrawWindow(window);
                Assert.That(Body.mass, Is.EqualTo(saved + 200f));
                Assert.That(window.PlayRows.Single(item => item.Name == Mass).Note, Is.Null);

                // 試している間に設定も別の値に変わったら、残す値を選ぶまで車両にも書かない。
                window.WorkingValues.mass = saved + 300f;
                _settings.mass = saved + 400f;
                window.Reapply();
                Assert.That(window.Messages.Single(), Does.StartWith("Error 再適用しませんでした"));
                window.Respawn();
                Assert.That(window.Messages.Single(), Does.StartWith("Error 出し直しませんでした"));
                Assert.That(Body.mass, Is.EqualTo(saved + 200f));
            }
            finally
            {
                window.Close();
                _settings.mass = saved;
                TestWorkspace.Save(_settings);
            }
        }

        [UnityTest]
        public IEnumerator 同じPrefabの二台の片方だけに適用し出し直した車両が適用の記録を引き継ぐ()
        {
            yield return Place();
            _other = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + new Vector3(30f, 0f, 0f), Quaternion.identity);
            UdonBehaviour other = YakimaTankRuntimeValues.FindVehicle(_other);
            yield return WaitReady(other);
            float mass = Body.mass;
            var window = OpenPlayWindow();
            try
            {
                window.WorkingValues.mass = mass + 100f;
                window.Respawn();
                Assert.That(window.Messages.Single(), Does.StartWith("出し直しました"), string.Join("\n", window.Messages));
                yield return PhysicsSeconds(0.5f);
                DrawWindow(window);
                Assert.That(window.Targets.Current?.Vehicle, Is.Not.Null.And.Not.SameAs(other), window.SceneStatus);
                _vehicle = window.Targets.Current.Vehicle;
                _vehicleRoot = _vehicle.gameObject;

                Assert.That((Body.mass, _other.GetComponent<Rigidbody>().mass), Is.EqualTo((mass + 100f, mass)));
                Assert.That(window.PlayRows.Single(row => row.Name == Mass).Applied, Is.EqualTo(mass + 100f));
                Assert.That(YakimaTankPlayTuning.AppliedTo(other), Is.Null);

                window.SelectTarget(other);
                DrawWindow(window);
                Assert.That(window.PlayRows.Single(row => row.Name == Mass).Applied, Is.Null, "ほかの車両の記録を見せた");
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator 履帯の周期を試すと選んだ車両だけに入り設定は変わらない()
        {
            yield return Place(settings: TrackSettings(false));
            const string cycle = nameof(YakimaTankSetupSettingsV0_8.leftTrackCycleMeters);
            float saved = _settings.leftTrackCycleMeters;
            _other = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + new Vector3(30f, 0f, 0f), Quaternion.identity);
            UdonBehaviour other = YakimaTankRuntimeValues.FindVehicle(_other);
            yield return WaitReady(other);
            var window = OpenPlayWindow();
            try
            {
                window.WorkingValues.leftTrackCycleMeters = saved * 2f;
                window.Reapply();
                Assert.That(window.Messages.Single(), Does.StartWith("再適用しました"), string.Join("\n", window.Messages));
                DrawWindow(window);
                Assert.That(Part(typeof(YakimaTankVehicleEffects)).GetProgramVariable(nameof(YakimaTankVehicleEffects.leftTrackCycleMeters)), Is.EqualTo(saved * 2f));
                Assert.That(YakimaTankRuntimeValues.FindBehaviour(_other, typeof(YakimaTankVehicleEffects))
                    .GetProgramVariable(nameof(YakimaTankVehicleEffects.leftTrackCycleMeters)), Is.EqualTo(saved), "選んでいない車両にも入った");
                Assert.That(YakimaTankPlayTuning.AppliedTo(other), Is.Null);
                Assert.That(window.PlayRows.Single(row => row.Name == cycle).Note, Does.Contain("適用済み"));
                Assert.That((_settings.leftTrackCycleMeters, EditorUtility.IsDirty(_settings)), Is.EqualTo((saved, false)));
            }
            finally
            {
                window.Close();
            }
        }

        private const string Mass = nameof(YakimaTankSetupSettingsV0_8.mass);

        /// <summary>今の設定と車両を選んだ「Play で調整」の画面。</summary>
        private YakimaTankSetupWindow OpenPlayWindow()
        {
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            var serialized = new SerializedObject(window);
            serialized.FindProperty("settings").objectReferenceValue = _settings;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            window.ShowPopup();
            window.SelectTarget(_vehicle);
            DrawWindow(window);
            Assert.That(window.ShowsPlay, Is.True);
            return window;
        }

        private static YakimaTankSceneLine[] SeatLines(YakimaTankSetupWindow window)
        {
            return window.SceneLines.Lines.Where(line => line.Shape.Kind == YakimaTankShapeKind.Seat).ToArray();
        }

        private static void DrawWindow(YakimaTankSetupWindow window)
        {
            window.SendEvent(new Event { type = EventType.Layout });
            window.SendEvent(new Event { type = EventType.Repaint });
        }
    }
}
