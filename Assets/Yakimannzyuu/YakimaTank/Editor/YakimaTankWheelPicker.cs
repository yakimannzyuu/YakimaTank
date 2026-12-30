using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 転輪を、決まった形の階層から拾う。形は次の 2 つで、<see cref="RootName"/> があればそちらだけを見る。
    /// 1. モデルの中にただ 1 つある <see cref="RootName"/> の子のうち、名前が「Left」「Right」に「Suspension」か「Suspention」を続けて始まるものを
    ///    左右のサスペンションとし、その子で名前が「Wheel」で始まるものを、その側の転輪にする。
    /// 2. モデルの中に 1 つずつある <see cref="LeftRootName"/> と <see cref="RightRootName"/> の直下の、名前が転輪の部位を、その側の転輪にする。
    /// 並びは階層の兄弟の順のまま。名前では並べ替えない（名前の順では Wheel10 が Wheel2 の前に来る）。
    /// 階層の名前の大文字と小文字は区別する。形に合わなければ何も拾わず、対応は利用者が手で決める。
    /// </summary>
    public static class YakimaTankWheelPicker
    {
        public const string RootName = "WheelsRoot";
        internal const string LeftRootName = "Wheels_Root.L";
        internal const string RightRootName = "Wheels_Root.R";

        private static readonly Regex SuspensionPattern = new Regex("^(?<side>Left|Right)Suspen[ts]ion", RegexOptions.CultureInvariant);
        private const string WheelPrefix = "Wheel";

        /// <summary>拾えたら true。左右のどちらかでも 1 つも拾えなければ false で、どちらも空の配列にする。</summary>
        public static bool TryPick(Transform modelRoot, out Transform[] left, out Transform[] right, out string reason)
        {
            left = new Transform[0];
            right = new Transform[0];
            Transform[] roots = Named(modelRoot, RootName);
            if (roots.Length == 0)
            {
                return TryPickSides(modelRoot, ref left, ref right, out reason);
            }

            if (roots.Length != 1)
            {
                reason = $"モデルの中に {RootName} が {roots.Length} 個あり、どれか決まりません。";
                return false;
            }

            var leftWheels = new List<Transform>();
            var rightWheels = new List<Transform>();
            foreach (Transform suspension in Children(roots[0]))
            {
                Match match = SuspensionPattern.Match(suspension.name);
                if (!match.Success)
                {
                    continue;
                }

                List<Transform> side = match.Groups["side"].Value == "Left" ? leftWheels : rightWheels;
                side.AddRange(Children(suspension).Where(IsWheel));
            }

            if (leftWheels.Count == 0 || rightWheels.Count == 0)
            {
                reason = $"{RootName} の下の左右のサスペンション（Left…Suspension・Right…Suspension。Suspention も可）の子に、Wheel で始まる輪がありません" +
                         $"（左 {leftWheels.Count}・右 {rightWheels.Count}）。";
                return false;
            }

            left = leftWheels.ToArray();
            right = rightWheels.ToArray();
            reason = null;
            return true;
        }

        /// <summary>輪をまとめる親の名前。親を転輪にすると、中の輪がまとめて 1 個になる。</summary>
        internal static bool IsRoot(string name)
        {
            return name == RootName || IsSideRoot(name);
        }

        /// <summary>FBX の書き出しが骨の先に足す、末端のボーン。元の骨の名前を含むので、輪の語だけでは輪と見分けられない。</summary>
        internal static bool IsEndBone(Transform part)
        {
            return part.name.EndsWith("_end", System.StringComparison.OrdinalIgnoreCase) && !YakimaTankBounds.HasMesh(part);
        }

        /// <summary>拾う形の階層の中で、転輪の場所にある部位。メッシュがなくても転輪とみなす根拠にする。</summary>
        internal static bool IsWheel(Transform part)
        {
            Transform parent = part.parent;
            if (parent == null)
            {
                return false;
            }

            if (IsSideRoot(parent.name))
            {
                return !IsEndBone(part) && YakimaTankPartCandidates.KindOf(part.name) == YakimaTankPartKind.RoadWheel;
            }

            return parent.parent != null && parent.parent.name == RootName && SuspensionPattern.IsMatch(parent.name) &&
                   part.name.StartsWith(WheelPrefix, System.StringComparison.Ordinal);
        }

        private static bool TryPickSides(Transform modelRoot, ref Transform[] left, ref Transform[] right, out string reason)
        {
            Transform[] leftRoots = Named(modelRoot, LeftRootName);
            Transform[] rightRoots = Named(modelRoot, RightRootName);
            if (leftRoots.Length == 0 && rightRoots.Length == 0)
            {
                reason = $"モデルの中に {RootName} も、{LeftRootName} と {RightRootName} もありません。";
                return false;
            }

            if (leftRoots.Length != 1 || rightRoots.Length != 1)
            {
                reason = $"{LeftRootName} と {RightRootName} が 1 つずつではありません（{LeftRootName} {leftRoots.Length} 個・{RightRootName} {rightRoots.Length} 個）。";
                return false;
            }

            Transform[] leftWheels = Children(leftRoots[0]).Where(IsWheel).ToArray();
            Transform[] rightWheels = Children(rightRoots[0]).Where(IsWheel).ToArray();
            if (leftWheels.Length == 0 || rightWheels.Length == 0)
            {
                reason = $"{LeftRootName} か {RightRootName} の直下に、名前が転輪の部位がありません（左 {leftWheels.Length}・右 {rightWheels.Length}）。";
                return false;
            }

            left = leftWheels;
            right = rightWheels;
            reason = null;
            return true;
        }

        private static bool IsSideRoot(string name)
        {
            return name == LeftRootName || name == RightRootName;
        }

        private static Transform[] Named(Transform modelRoot, string name)
        {
            return modelRoot.GetComponentsInChildren<Transform>(true).Where(node => node.name == name).ToArray();
        }

        private static IEnumerable<Transform> Children(Transform parent)
        {
            for (int index = 0; index < parent.childCount; index++)
            {
                yield return parent.GetChild(index);
            }
        }
    }
}
