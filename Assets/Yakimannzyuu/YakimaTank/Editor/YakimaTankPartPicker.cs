using System;
using System.Collections.Generic;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 検索できる階層の一覧。いちばん上に欄の候補の組、その下にモデルの全階層を並べる。
    /// 選んだ部位を渡すだけで、設定には書かない（書くか、確かめるだけかは、開いた側が決める）。
    /// </summary>
    internal sealed class YakimaTankPartPicker : AdvancedDropdown
    {
        private readonly IReadOnlyList<YakimaTankPartInfo> _candidates;
        private readonly IReadOnlyList<YakimaTankPartInfo> _parts;
        private readonly Action<Transform> _selected;

        internal YakimaTankPartPicker(IReadOnlyList<YakimaTankPartInfo> candidates, IReadOnlyList<YakimaTankPartInfo> parts, Action<Transform> selected)
            : base(new AdvancedDropdownState())
        {
            _candidates = candidates;
            _parts = parts;
            _selected = selected;
            minimumSize = new Vector2(320f, 360f);
        }

        protected override AdvancedDropdownItem BuildRoot()
        {
            var root = new AdvancedDropdownItem("部位を選ぶ");

            // 子のない組は、押すと何も起きずに一覧が閉じる行になるので、候補があるときだけ出す。
            if (_candidates.Count > 0)
            {
                var group = new AdvancedDropdownItem($"候補（{_candidates.Count}）");
                foreach (YakimaTankPartInfo info in _candidates)
                {
                    group.AddChild(new PartItem("候補：" + Text(info), info.Part));
                }

                root.AddChild(group);
                root.AddSeparator();
            }

            // 全階層は入れ子にせず、パスで 1 列に並べる。AdvancedDropdown の検索は末端の行だけを探すので、入れ子にすると子を持つ部位が見つからない。
            foreach (YakimaTankPartInfo info in _parts)
            {
                root.AddChild(new PartItem(Text(info), info.Part));
            }

            return root;
        }

        protected override void ItemSelected(AdvancedDropdownItem item)
        {
            if (item is PartItem selected)
            {
                _selected(selected.Part);
            }
        }

        /// <summary>一覧の 1 行。検索はこの文字の一部に当てる（大文字と小文字を区別しない）。</summary>
        internal static string Text(YakimaTankPartInfo info)
        {
            return $"{info.DisplayPath}　{YakimaTankPartCandidates.Text(info.Side)}・メッシュ{(info.HasMesh ? "あり" : "なし")}";
        }

        private sealed class PartItem : AdvancedDropdownItem
        {
            internal readonly Transform Part;

            internal PartItem(string text, Transform part) : base(text)
            {
                Part = part;
            }
        }
    }
}
