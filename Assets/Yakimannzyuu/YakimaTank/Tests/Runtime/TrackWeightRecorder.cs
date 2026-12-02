using System.Collections.Generic;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// アニメーションの評価が済んだ後（LateUpdate）の blendShape の重みを、フレームごとに残す。
    /// 試験のコルーチンは評価の前に再開するので、そこで読むと前のフレームの値になり、評価されたフレームを数えられない。
    /// </summary>
    public sealed class TrackWeightRecorder : MonoBehaviour
    {
        public readonly List<int> Frames = new List<int>();
        public readonly List<float[]> Weights = new List<float[]>();

        private SkinnedMeshRenderer _target;
        private int[] _indices;

        public void Watch(SkinnedMeshRenderer target, string[] shapes)
        {
            _target = target;
            _indices = new int[shapes.Length];
            for (int i = 0; i < shapes.Length; i++)
            {
                _indices[i] = target.sharedMesh.GetBlendShapeIndex(shapes[i]);
            }
        }

        public void Clear()
        {
            Frames.Clear();
            Weights.Clear();
        }

        private void LateUpdate()
        {
            if (_target == null)
            {
                return;
            }

            var weights = new float[_indices.Length];
            for (int i = 0; i < _indices.Length; i++)
            {
                weights[i] = _target.GetBlendShapeWeight(_indices[i]);
            }

            Frames.Add(Time.frameCount);
            Weights.Add(weights);
        }
    }
}
