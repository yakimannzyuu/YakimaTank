using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;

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
