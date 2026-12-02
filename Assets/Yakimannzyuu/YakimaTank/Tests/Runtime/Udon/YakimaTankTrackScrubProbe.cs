using UdonSharp;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Tests.Udon
{
    /// <summary>
    /// #14 T1 の試験用。表示用 Animator の左右のレイヤーに、Udon から位相を入れる。
    /// 製品の演出 Udon（T7）が呼ぶ所と同じ Update で呼び、評価されるフレームのずれを製品と揃える。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class YakimaTankTrackScrubProbe : UdonSharpBehaviour
    {
        public Animator display;

        public int leftLayer;
        public int leftState;
        public float leftPhase;
        public bool playLeft;

        public int rightLayer;
        public int rightState;
        public float rightPhase;
        public bool playRight;

        /// <summary>次の Update で 1 回だけ呼ぶ。</summary>
        public bool requested;

        /// <summary>毎 Update で呼ぶ。止まった車両が同じ位相を入れ続ける場合を試す。</summary>
        public bool continuous;

        /// <summary>試験は変数の値ではなく Renderer の重みで判定する。これは Udon が実際に Play まで進んだかを分けるためだけに使う。</summary>
        public int playCount;

        /// <summary>プログラムが読み込まれる前に試験が変数を入れると、Prefab の値で上書きされる。読み込みを待つための印。</summary>
        public bool ready;

        private void Start()
        {
            ready = true;
        }

        private void Update()
        {
            if (!requested && !continuous)
            {
                return;
            }

            requested = false;
            if (playLeft)
            {
                display.Play(leftState, leftLayer, leftPhase);
            }

            if (playRight)
            {
                display.Play(rightState, rightLayer, rightPhase);
            }

            playCount++;
        }
    }
}
