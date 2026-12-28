using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>手順 1 の先頭の「差し替えで確認する項目」。計画と書き込みは YakimaTankModelRebind に任せる。</summary>
    public sealed partial class YakimaTankSetupWindow
    {
        private YakimaTankModelRebind _rebind;
        private bool _rebindMatchesOpen = true;

        // 計画を作ったときの入力。変わったときだけ作り直す（旧モデルの全階層も調べるので、描くたびには作らない）。
        private string _rebindJson;
        private Settings _rebindSettings;
        private YakimaTankPartCandidates _rebindParts;

        /// <summary>今見せている計画。旧参照がなければ null。</summary>
        internal YakimaTankModelRebind Rebind => _rebind;

        /// <summary>計画の作り直しは Layout だけで行う。途中で行が増減すると、Layout と描画の数が合わなくなる。</summary>
        private void UpdateRebind()
        {
            string json = EditorJsonUtility.ToJson(settings);
            if (_rebindSettings == settings && _rebindJson == json && _rebindParts == _parts)
            {
                return;
            }

            _rebindSettings = settings;
            _rebindJson = json;
            _rebindParts = _parts;
            YakimaTankModelRebind current = YakimaTankModelRebind.Create(settings, _parts);

            // 数値だけの変更では、選びかけの行を残す。旧参照か候補が変わったら、古い計画の選択は引き継がない。
            _rebind = current.Items.Count == 0 ? null
                : _rebind != null && _rebind.IsSameAs(current) ? _rebind
                : current;
        }

        private void DrawRebind(SerializedObject serialized, GameObject model)
        {
            if (Event.current.type == EventType.Layout)
            {
                UpdateRebind();
            }

            if (_rebind == null)
            {
                return;
            }

            YakimaTankRebindItem[] matches = _rebind.Items.Where(item => item.State == YakimaTankRebindState.Match).ToArray();
            YakimaTankRebindItem[] others = _rebind.Items.Where(item => item.State != YakimaTankRebindState.Match).ToArray();
            EditorGUILayout.Space();
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"差し替えで確認する項目（{_rebind.Items.Count}）", EditorStyles.boldLabel);
                EditorGUILayout.LabelField($"今のモデル「{model.name}」の外を指す参照です。個別に選ぶ {others.Length} 件 ／ 一致候補 {matches.Length} 件。反映するまで設定は変わりません。" +
                    "数値・配列の順・履帯のクリップ・音・演出の Prefab・出力先・配置はそのまま残します。今のモデルで使えない履帯のクリップは、手順 6 に Warning が出ます。", EditorStyles.wordWrappedMiniLabel);
                foreach (YakimaTankRebindItem item in others)
                {
                    DrawRebindItem(serialized, item);
                }

                if (matches.Length > 0)
                {
                    _rebindMatchesOpen = EditorGUILayout.Foldout(_rebindMatchesOpen, $"一致候補（{matches.Length}）", true);
                    if (_rebindMatchesOpen)
                    {
                        foreach (YakimaTankRebindItem item in matches)
                        {
                            DrawRebindItem(serialized, item);
                        }
                    }

                    if (GUILayout.Button($"一致候補 {matches.Length} 件をまとめて選ぶ"))
                    {
                        _rebind.SelectMatches();
                    }
                }

                int selected = _rebind.SelectedCount;
                EditorGUILayout.LabelField($"選んだ {selected} 件を反映すると、残りは {_rebind.Items.Count - selected} 件です。残っている間は生成できません。", EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(selected == 0))
                    {
                        if (GUILayout.Button($"選んだ {selected} 件を反映"))
                        {
                            EditRebind(serialized, () => YakimaTankModelRebind.Apply(_rebind), $"{selected} 件を結び直しました。Undo 1 回で戻せます。設定アセットのファイルにはまだ保存していません（「生成」で保存します）。");
                        }

                        if (GUILayout.Button("選択をやめる", GUILayout.Width(90f)))
                        {
                            // 手動で選んだ部位も捨てるので、計画ごと作り直す。
                            _rebind = YakimaTankModelRebind.Create(settings, _parts);
                            _rebindJson = null;
                            Repaint();
                        }
                    }
                }
            }
        }

        private void DrawRebindItem(SerializedObject serialized, YakimaTankRebindItem item)
        {
            using (var row = new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                MarkRow(YakimaTankDiagnosticNavigation.RebindRow(item.Field), row.rect);
                using (new EditorGUILayout.HorizontalScope())
                {
                    // 選んだ部位が後で消えた行も、印を外せるようにしておく。外せないと、ほかの行の反映まで止まる。
                    using (new EditorGUI.DisabledScope(item.Target == null && !item.Selected))
                    {
                        item.Selected = EditorGUILayout.ToggleLeft(new GUIContent($"{Text(item)}　{YakimaTankFieldLabels.Label(item.Field)}", item.Field), item.Selected);
                    }

                    var pick = new GUIContent("選ぶ", "今のモデルの階層から、この位置に入れる部位を選びます。反映するまで設定は変わりません。");
                    Rect rect = GUILayoutUtility.GetRect(pick, GUI.skin.button, GUILayout.Width(44f));
                    if (GUI.Button(rect, pick))
                    {
                        OpenRebindPicker(rect, item);
                    }

                    if (item.CanClear && GUILayout.Button(item.IsListElement
                            ? new GUIContent("外す", "この要素を外します。すぐに設定を変え、後ろの番号が 1 つずつ詰まります。反映していないほかの行の選択は消えます。Undo で戻せます。")
                            : new GUIContent("解除", "この任意の割り当てを空にします。すぐに設定を変えます。反映していないほかの行の選択は消えます。Undo で戻せます。"), GUILayout.Width(44f)))
                    {
                        EditRebind(serialized, () => YakimaTankModelRebind.Clear(_rebind, item.Field), $"{YakimaTankFieldLabels.Label(item.Field)} を外しました。Undo で戻せます。");
                    }
                }

                EditorGUILayout.LabelField(DescribeRebind(item), EditorStyles.wordWrappedMiniLabel);
            }
        }

        private static string Text(YakimaTankRebindItem item)
        {
            return item.HasPick ? "［手動で指定］"
                : item.State == YakimaTankRebindState.Match ? "［一致］"
                : item.State == YakimaTankRebindState.Review ? "［個別に確認］"
                : "［候補なし］";
        }

        /// <summary>旧・新のモデル名と完全なパス、位置の差、そう分けた理由。</summary>
        private string DescribeRebind(YakimaTankRebindItem item)
        {
            string old = item.OldPath == null ? "見つからない参照" : $"{item.OldModel} の {DisplayPath(item.OldPath)}";
            YakimaTankPartInfo target = _parts.Find(item.Target);
            string next = target == null ? "未選択" : $"{_parts.Parts[0].Part.name} の {target.DisplayPath}";
            string distance = target == null || item.OldCenter == null ? string.Empty : $"\n位置の差：{Difference(item.OldCenter.Value, target.Center)}（今の向きの補正で比較）";
            return $"旧：{old}\n新：{next}{distance}{(item.HasPick ? string.Empty : "\n" + item.Reason)}";
        }

        private static string DisplayPath(string path)
        {
            return path.Length == 0 ? "(ルート)" : path;
        }

        private static string Difference(Vector3 old, Vector3 current)
        {
            Vector3 difference = current - old;
            return $"{difference.magnitude:0.###} m（右へ {difference.x:0.###}・上へ {difference.y:0.###}・前へ {difference.z:0.###}）";
        }

        private void OpenRebindPicker(Rect rect, YakimaTankRebindItem item)
        {
            YakimaTankModelRebind plan = _rebind;
            IReadOnlyList<YakimaTankPartInfo> parts = item.IsRenderer
                ? _parts.Parts.Where(info => info.Part.GetComponent<SkinnedMeshRenderer>() != null).ToArray()
                : _parts.Parts;
            new YakimaTankPartPicker(_parts.For(item.Field, settings), parts, part =>
            {
                // 一覧を開いている間に計画が作り直されると、同じ欄でも別の旧参照になり得る。
                ShowAssignError(item.Field, _rebind == plan ? plan.Pick(item.Field, part) : "選ぶ間に確認する項目が変わりました。選び直してください。");
                Repaint();
            }).Show(rect);
        }

        private void EditRebind(SerializedObject serialized, System.Func<string> edit, string done)
        {
            serialized.ApplyModifiedProperties();
            string error = edit();
            serialized.Update();
            _rebindJson = null;
            _checkField = null;
            _messages.Clear();
            _messages.Add(error != null ? "Error 差し替え：" + error : done);
            Repaint();
        }
    }
}
