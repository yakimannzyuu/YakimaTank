using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// シーンに置いた車両の開始姿勢（全車両リセット SPEC の RST-POSE）。
    /// シーンの車両には Editor の一覧の更新が開始姿勢を記録し、Play とビルドのときに U# が Udon へ写す（写ることは EditMode の配置のテストで確かめる）。
    /// ここでは写った後と同じく、Start の前に Udon へ開始姿勢を入れ、複製した位置ではなく記録した位置と向きを使い続けることを確かめる。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        /// <summary>非アクティブの入れ物の中で複製して登録し、開始姿勢を入れてから有効にする（U# が写した後のシーンの車両と同じ状態）。</summary>
        private GameObject CloneWithSpawnPose(Vector3 cloneAt, Vector3 spawnPosition, Quaternion spawnRotation)
        {
            var holder = new GameObject("BeforeStart");
            holder.SetActive(false);
            GameObject clone = Object.Instantiate(_prefab, cloneAt, Quaternion.identity, holder.transform);
            foreach (UdonBehaviour behaviour in clone.GetComponentsInChildren<UdonBehaviour>(true))
            {
                UdonManager.Instance.RegisterUdonBehaviour(behaviour);
            }

            UdonBehaviour vehicle = YakimaTankRuntimeValues.FindVehicle(clone);
            vehicle.SetProgramVariable(nameof(YakimaTankVehicle.hasSpawnPose), true);
            vehicle.SetProgramVariable(nameof(YakimaTankVehicle.spawnPosition), spawnPosition);
            vehicle.SetProgramVariable(nameof(YakimaTankVehicle.spawnRotation), spawnRotation);
            clone.transform.SetParent(null, true);
            Object.Destroy(holder);
            return clone;
        }

        [UnityTest]
        public IEnumerator 実行中は車両が動いていても開始姿勢を記録せずずれとしても数えない()
        {
            yield return Place();
            YakimaTankVehicle vehicle = YakimaTankSceneRegistry.FindVehicles(_vehicleRoot.scene).Single().vehicle;

            // シーンに置いた車両と同じく、開始姿勢の記録がある状態にする。記録がないと、ずれより先に「記録なし」と判定される。
            vehicle.hasSpawnPose = true;
            vehicle.spawnPosition = vehicle.body.transform.position;
            vehicle.spawnRotation = vehicle.body.transform.rotation;
            object udonBefore = _vehicle.GetProgramVariable(nameof(YakimaTankVehicle.spawnPosition));
            var before = (vehicle.hasSpawnPose, vehicle.spawnPosition, vehicle.spawnRotation);
            _vehicleRoot.transform.position += new Vector3(5f, 0f, 5f);

            Assert.That(YakimaTankSceneRegistry.RecordSpawnPoses(_vehicleRoot.scene), Is.Empty);
            Assert.That((vehicle.hasSpawnPose, vehicle.spawnPosition, vehicle.spawnRotation), Is.EqualTo(before));
            Assert.That(_vehicle.GetProgramVariable(nameof(YakimaTankVehicle.spawnPosition)), Is.EqualTo(udonBefore));
            Assert.That(YakimaTankSceneRegistry.SpawnPoses(_vehicleRoot.scene).Single().State, Is.EqualTo(YakimaTankSpawnPoseState.Recorded));
        }

        [UnityTest]
        public IEnumerator 開始姿勢のある2台は複製した位置ではなく各自の開始姿勢から始まり走った後の復活で記録し直さずにそこへ戻る()
        {
            yield return Place();
            float height = _vehicleRoot.transform.position.y;
            var spawns = new[]
            {
                (cloneAt: new Vector3(-60f, height, 60f), position: new Vector3(40f, height, 20f), rotation: Quaternion.Euler(0f, 90f, 0f)),
                (cloneAt: new Vector3(60f, height, 60f), position: new Vector3(-40f, height, -30f), rotation: Quaternion.Euler(0f, 225f, 0f))
            };
            var clones = new List<GameObject>();
            try
            {
                foreach (var spawn in spawns)
                {
                    clones.Add(CloneWithSpawnPose(spawn.cloneAt, spawn.position, spawn.rotation));
                }

                foreach (GameObject clone in clones)
                {
                    yield return WaitReady(YakimaTankRuntimeValues.FindVehicle(clone));
                }

                // Start の後に数フレームの物理が進み、転輪のばねで少し沈むので、許容差は戻した直後より広い。複製した位置は 80 m 以上離れている。
                for (int i = 0; i < clones.Count; i++)
                {
                    Transform body = clones[i].transform;
                    Assert.That(Vector3.Distance(body.position, spawns[i].position), Is.LessThan(0.1f), $"{i} 台目が開始位置から始まらない");
                    Assert.That(Quaternion.Angle(body.rotation, spawns[i].rotation), Is.LessThan(1f), $"{i} 台目が開始の向きで始まらない");
                }

                foreach (GameObject clone in clones)
                {
                    SetInputOn(YakimaTankRuntimeValues.FindVehicle(clone), 1f, 0.5f, 0f);
                }

                yield return PhysicsSeconds(2f);
                for (int i = 0; i < clones.Count; i++)
                {
                    Assert.That(Vector3.Distance(clones[i].transform.position, spawns[i].position), Is.GreaterThan(0.3f), $"{i} 台目が走っていない（判定にならない）");
                }

                foreach (GameObject clone in clones)
                {
                    YakimaTankRuntimeValues.FindVehicle(clone).SendCustomEvent(nameof(YakimaTankVehicle._Respawn));
                }

                for (int i = 0; i < clones.Count; i++)
                {
                    UdonBehaviour vehicle = YakimaTankRuntimeValues.FindVehicle(clones[i]);
                    Transform body = clones[i].transform;
                    Assert.That(Vector3.Distance(body.position, spawns[i].position), Is.LessThan(0.01f), $"{i} 台目が開始位置に戻らない");
                    Assert.That(Quaternion.Angle(body.rotation, spawns[i].rotation), Is.LessThan(0.1f), $"{i} 台目が開始の向きに戻らない");
                    Assert.That(clones[i].GetComponent<Rigidbody>().velocity.magnitude, Is.LessThan(0.01f), $"{i} 台目の速度が残っている");
                    Assert.That(vehicle.GetProgramVariable(nameof(YakimaTankVehicle.spawnPosition)), Is.EqualTo(spawns[i].position), $"{i} 台目の開始位置を記録し直した");
                    Assert.That(vehicle.GetProgramVariable(nameof(YakimaTankVehicle.spawnRotation)), Is.EqualTo(spawns[i].rotation), $"{i} 台目の開始の向きを記録し直した");
                }
            }
            finally
            {
                // 消す前に止める。動いたままシーンを閉じると、後のテストの間に消えた Udon に触れる（RestoreTimingAfterSession と同じ）。
                foreach (GameObject clone in clones)
                {
                    clone.SetActive(false);
                }
            }
        }
    }
}
