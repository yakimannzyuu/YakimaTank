using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 転輪を、決まった形の階層から拾う。モデルの中にただ 1 つある <see cref="RootName"/> の子のうち、
    /// 名前が「Left」「Right」に「Suspention」か「Suspension」を続けて始まるものを左右のサスペンションとし、
    /// その子で名前が「Wheel」で始まるものを、その側の転輪にする。
    /// 並びは階層の兄弟の順のまま。名前では並べ替えない（名前の順では Wheel10 が Wheel2 の前に来る）。
    /// 名前の大文字と小文字は区別する。形に合わなければ何も拾わず、対応は利用者が手で決める。
    /// </summary>
    public static class YakimaTankWheelPicker
    {
        public const string RootName = "WheelsRoot";

        // 綴りは「Suspention」と「Suspension」の両方を受ける。前者は、この形を使うモデルの実際の綴り。
        private static readonly Regex SuspensionPattern = new Regex("^(?<side>Left|Right)Suspen[ts]ion", RegexOptions.CultureInvariant);
        private const string WheelPrefix = "Wheel";

        /// <summary>拾えたら true。左右のどちらかでも 1 つも拾えなければ false で、どちらも空の配列にする。</summary>
        public static bool TryPick(Transform modelRoot, out Transform[] left, out Transform[] right, out string reason)
        {
            left = new Transform[0];
            right = new Transform[0];
            Transform[] roots = modelRoot.GetComponentsInChildren<Transform>(true).Where(node => node.name == RootName).ToArray();
            if (roots.Length != 1)
            {
                reason = roots.Length == 0
                    ? $"モデルの中に {RootName} がありません。"
                    : $"モデルの中に {RootName} が {roots.Length} 個あり、どれか決まりません。";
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
                side.AddRange(Children(suspension).Where(child => child.name.StartsWith(WheelPrefix, System.StringComparison.Ordinal)));
            }

            if (leftWheels.Count == 0 || rightWheels.Count == 0)
            {
                reason = $"{RootName} の下の左右のサスペンション（Left…Suspention・Right…Suspention）の子に、Wheel で始まる輪がありません" +
                         $"（左 {leftWheels.Count}・右 {rightWheels.Count}）。";
                return false;
            }

            left = leftWheels.ToArray();
            right = rightWheels.ToArray();
            reason = null;
            return true;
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
