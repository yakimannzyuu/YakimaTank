using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 参照の欄の選択肢。先頭が「なし」、続いて候補。今の参照が候補にないとき（モデルを替えた後の旧参照など）は、
    /// 末尾に今の参照の行を足して選んだ状態にする。「なし」で代用すると、開いて描いただけで旧参照が消える。
    /// </summary>
    internal sealed class YakimaTankReferenceChoices
    {
        private readonly IReadOnlyList<Object> _choices;

        internal YakimaTankReferenceChoices(SerializedProperty property, IReadOnlyList<Object> choices, IReadOnlyList<string> labels, string none = "(なし)")
        {
            _choices = choices;
            var options = new List<string> { none };
            options.AddRange(labels);

            // 消えたアセットへの参照は、値は null に見えても ID が残る。
            Object current = property?.objectReferenceValue;
            if (current != null)
            {
                Index = choices.ToList().IndexOf(current) + 1;
                IsUnresolved = Index == 0;
            }
            else
            {
                IsUnresolved = property != null && property.objectReferenceInstanceIDValue != 0;
            }

            if (IsUnresolved)
            {
                Index = options.Count;
                options.Add(current != null ? $"今のモデルの候補にない参照：{current.name}" : "見つからない参照");
            }

            Options = options.ToArray();
        }

        internal string[] Options { get; }

        /// <summary>今の参照の行。</summary>
        internal int Index { get; }

        /// <summary>今の参照が、候補にも「なし」にも当たらない。</summary>
        internal bool IsUnresolved { get; }

        /// <summary>選んだ行の参照。</summary>
        internal Object At(int selected)
        {
            return selected == 0 ? null : _choices[selected - 1];
        }

        /// <summary>選び直したときだけ書く。書いたら true。</summary>
        internal bool Assign(SerializedProperty property, int selected)
        {
            if (selected == Index)
            {
                return false;
            }

            property.objectReferenceValue = At(selected);
            return true;
        }
    }
}
