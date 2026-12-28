using System.Collections;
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

        private static void DrawWindow(YakimaTankSetupWindow window)
        {
            window.SendEvent(new Event { type = EventType.Layout });
            window.SendEvent(new Event { type = EventType.Repaint });
        }
    }
}
