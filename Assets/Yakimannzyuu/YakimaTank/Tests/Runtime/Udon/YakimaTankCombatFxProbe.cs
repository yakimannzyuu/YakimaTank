using UdonSharp;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Tests.Udon
{
    /// <summary>
    /// #15 S2 の試験用。SPEC §1.5 の案（着弾の容器を車両から外してワールドに固定し、スロットを無効→有効で再生する）を、
    /// 製品に結線する前に Udon で動かす。製品の演出 Udon（S3 以降）はこれを使わない。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class YakimaTankCombatFxProbe : UdonSharpBehaviour
    {
        /// <summary>生成時には車両の下にある、着弾のスロットの親。</summary>
        public Transform container;

        public GameObject[] slots;

        /// <summary>スロットごとの細かい粒（遠くで発火したら出さない）。スロットの同じ添字。</summary>
        public GameObject[] fineParts;

        /// <summary>破壊中の煙の代わり。車両に付いて動く。</summary>
        public GameObject loopEffect;

        /// <summary>距離 LOD の視点。製品ではローカルのプレイヤーの頭になる。</summary>
        public Transform viewer;

        public float lodDistance;

        /// <summary>案の確認用。無効化の最中に容器を元の親へ戻してみる。</summary>
        public bool returnHomeOnDisable;

        public bool impactRequested;
        public Vector3 impactPoint;
        public Vector3 impactNormal;

        public bool loopRequested;
        public bool loopActive;

        public int nextSlot;
        public int impactCount;
        public int loopCount;
        public Transform home;

        /// <summary>プログラムが読み込まれる前に試験が変数を入れると、Prefab の値で上書きされる。読み込みを待つための印。</summary>
        public bool ready;

        private void Start()
        {
            home = container.parent;
            container.SetParent(null, true);
            ready = true;
        }

        private void OnEnable()
        {
            // 初回は Start の前なので、容器はまだ車両の下にある。2 回目からは外したまま止めてあるので、動かせる状態に戻す。
            // スロットは無効のままにする。有効に戻すと、使い終えたスロットが前の地点で鳴り直す。
            if (ready && container != null && container.parent != home)
            {
                container.gameObject.SetActive(true);
            }
        }

        private void OnDisable()
        {
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i].SetActive(false);
            }

            if (container == null || container.parent == home)
            {
                return;
            }

            if (returnHomeOnDisable)
            {
                container.SetParent(home, true);
                return;
            }

            container.gameObject.SetActive(false);
        }

        private void OnDestroy()
        {
            // 外した容器は車両と一緒には消えない。
            if (container != null)
            {
                Destroy(container.gameObject);
            }
        }

        private void Update()
        {
            if (impactRequested)
            {
                impactRequested = false;
                _Impact();
            }

            if (loopRequested)
            {
                loopRequested = false;
                loopEffect.SetActive(loopActive);
                loopCount++;
            }
        }

        private void _Impact()
        {
            int index = nextSlot;
            nextSlot = (nextSlot + 1) % slots.Length;
            GameObject slot = slots[index];

            // 無効にしてから動かす。有効なまま動かすと、鳴っている音（と Local Simulation Space の粒）が新しい地点へ飛ぶ。
            slot.SetActive(false);
            slot.transform.SetPositionAndRotation(impactPoint, Quaternion.FromToRotation(Vector3.up, impactNormal));
            GameObject fine = fineParts[index];
            if (fine != null)
            {
                fine.SetActive(viewer == null || Vector3.Distance(viewer.position, impactPoint) <= lodDistance);
            }

            slot.SetActive(true);
            impactCount++;
        }
    }
}
