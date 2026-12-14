using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// 付けた GameObject が有効になった回数と、そのときのワールドの位置と前・上の向きを残す。
    /// 無効 → 有効の切り替えは、同じフレームの中で終わると activeSelf を見ても分からないので、OnEnable で 1 回ずつ数える。
    /// 有効になった瞬間の姿勢を残すのは、姿勢を合わせてから有効にしたか（後から動かしたのではないか）を見分けるため。
    /// </summary>
    public sealed class ActivationRecorder : MonoBehaviour
    {
        public int Count;
        public Vector3 Position;
        public Vector3 Forward;
        public Vector3 Up;

        private void OnEnable()
        {
            Count++;
            Position = transform.position;
            Forward = transform.forward;
            Up = transform.up;
        }
    }
}
