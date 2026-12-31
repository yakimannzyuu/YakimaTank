using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>検証の結果の表示（手順の件数・行の下・下の帯・手順 8 の一覧）と、診断から行への移動。検証と行の対応は YakimaTankDiagnosticNavigation に任せる。</summary>
    public sealed partial class YakimaTankSetupWindow
    {
        private IReadOnlyList<YakimaTankDiagnosticEntry> _diagnostics = new YakimaTankDiagnosticEntry[0];
        private IReadOnlyList<YakimaTankMuzzleFix> _muzzleFixes = new YakimaTankMuzzleFix[0];

        // 検証したときの入力。変わったときだけ検証し直す（全部の輪のメッシュの範囲も調べるので、描くたびには流さない）。
        private Settings _diagnosticsSettings;
        private string _diagnosticsJson;
        private int _dirtyCount;

        /// <summary>今見せている診断。</summary>
        internal IReadOnlyList<YakimaTankDiagnosticEntry> Diagnostics => _diagnostics;

        /// <summary>「生成」を押せるか。</summary>
        internal bool CanGenerate => !_diagnostics.Any(entry => entry.IsError);

        /// <summary>検証のし直しは Layout だけで行う。途中で行が増減すると、Layout と描画の数が合わなくなる。</summary>
        private void UpdateDiagnostics()
        {
            string json = EditorJsonUtility.ToJson(settings);
            if (_diagnosticsSettings == settings && _diagnosticsJson == json && _outputVersion == YakimaTankOutputRecord.Version)
            {
                return;
            }

            _diagnosticsSettings = settings;
            _diagnosticsJson = json;
            _diagnostics = YakimaTankDiagnosticNavigation.Collect(settings);
            _muzzleFixes = YakimaTankMuzzle.Fixes(settings);
            _outputVersion = YakimaTankOutputRecord.Version;
            _output = YakimaTankOutputRecord.Evaluate(settings);
        }

        /// <summary>Inspector などでの変更と、Scene で車両を動かしたことは、このウィンドウを描き直さない。変わったときだけ描き直して検証に回す。</summary>
        private void OnInspectorUpdate()
        {
            int count = settings == null ? 0 : EditorUtility.GetDirtyCount(settings);
            if (count != _dirtyCount || (settings != null && _outputVersion != YakimaTankOutputRecord.Version) || HasShownVehicleMoved() || targets.HasMissing)
            {
                _dirtyCount = count;
                Repaint();
            }
        }

        /// <summary>行の下に、その欄の診断を出す。転輪の半径の診断は手順 1 に数えるが、欄が同じなので手順 2 の行の下にも出す。</summary>
        private void DrawRowDiagnostics(string row)
        {
            foreach (YakimaTankDiagnosticEntry entry in _diagnostics.Where(entry => entry.Rows.Contains(row)))
            {
                EditorGUILayout.HelpBox(entry.Diagnostic.Message, TypeOf(entry));

                // 左右の重複など、もう一方の欄を直してもよい診断。
                if (entry.Places.Count > 1)
                {
                    DrawPlaceButtons(entry, entry.Places.Where(place => place.Field != row).ToArray());
                }
            }
        }

        /// <summary>手順 8 の一覧。狭い幅でも、件数と理由からここへ来れば、どの診断の欄にも移れる。</summary>
        private void DrawDiagnosticList()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"設定の診断（{YakimaTankDiagnosticNavigation.CountText(_diagnostics, true) ?? "なし"}）", EditorStyles.boldLabel);
            foreach (YakimaTankDiagnosticEntry entry in _diagnostics)
            {
                using (var row = new EditorGUILayout.VerticalScope())
                {
                    MarkRow(YakimaTankDiagnosticNavigation.ListRow(entry.Diagnostic), row.rect);
                    EditorGUILayout.HelpBox(Describe(entry), TypeOf(entry));
                    if (entry.NeedsInspector)
                    {
                        if (GUILayout.Button("設定アセットを Inspector で開く"))
                        {
                            EditorUtility.OpenPropertyEditor(settings);
                        }
                    }
                    else if (!string.IsNullOrEmpty(entry.Diagnostic.Field))
                    {
                        DrawPlaceButtons(entry, entry.Places);
                    }
                }
            }
        }

        private void DrawPlaceButtons(YakimaTankDiagnosticEntry entry, IReadOnlyList<YakimaTankDiagnosticPlace> places)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                foreach (YakimaTankDiagnosticPlace place in places)
                {
                    if (GUILayout.Button(new GUIContent($"{YakimaTankFieldLabels.Label(place.Field)} を確認", place.Path == null ? place.Field : $"{place.Field}\n{place.Path}")))
                    {
                        GoTo(entry, place);
                    }
                }
            }
        }

        /// <summary>一覧の 1 件。編集欄のない項目には、今の値と直す場所を添える。</summary>
        private string Describe(YakimaTankDiagnosticEntry entry)
        {
            SetupDiagnostic diagnostic = entry.Diagnostic;
            if (string.IsNullOrEmpty(diagnostic.Field))
            {
                return diagnostic.Message;
            }

            string text = $"{YakimaTankFieldLabels.Label(diagnostic.Field)}：{diagnostic.Message}";
            if (!entry.NeedsInspector)
            {
                return $"手順 {(int)entry.Step}　{text}";
            }

            string value = YakimaTankDiagnosticNavigation.CurrentValue(settings, diagnostic.Field);
            return $"{text}{(value == null ? string.Empty : $"\n今の値：{value}")}\n直す場所：設定アセットの Inspector の「{diagnostic.Field}」";
        }

        private static MessageType TypeOf(YakimaTankDiagnosticEntry entry)
        {
            return entry.IsError ? MessageType.Error : MessageType.Warning;
        }

        /// <summary>下の帯の、件数・生成できない理由・移動。Play 中でも見て回れるよう、生成のボタンと一緒に止めない。</summary>
        private void DrawDiagnosticSummary()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"設定：{YakimaTankDiagnosticNavigation.CountText(_diagnostics, true) ?? "診断なし"}", GUILayout.MinWidth(60f));
                if (_diagnostics.Count > 0 && GUILayout.Button("最初の問題へ", GUILayout.Width(90f)))
                {
                    GoTo(_diagnostics[0], _diagnostics[0].Places[0]);
                }

                if (GUILayout.Button("一覧（手順 8）", GUILayout.Width(100f)))
                {
                    SelectStep(YakimaTankSetupStep.Output);
                }
            }

            if (!CanGenerate)
            {
                EditorGUILayout.LabelField("生成できません。" + FirstError(_diagnostics), EditorStyles.wordWrappedMiniLabel);
            }
        }

        /// <summary>最初の Error の 1 行目。2 行目からの対象の一覧まで出すと、下の帯が手順の中身を押し出す（全文は行の下と手順 8）。</summary>
        internal static string FirstError(IReadOnlyList<YakimaTankDiagnosticEntry> entries)
        {
            SetupDiagnostic first = entries.First(entry => entry.IsError).Diagnostic;
            string message = first.Message.Split('\n')[0];
            return string.IsNullOrEmpty(first.Field) ? message : $"{YakimaTankFieldLabels.Label(first.Field)}：{message}";
        }

        /// <summary>診断の欄がある手順を開き、行に印を付ける。行き先は、診断を作ったときでなく今の設定で決め直す。</summary>
        internal void GoTo(YakimaTankDiagnosticEntry entry, YakimaTankDiagnosticPlace place)
        {
            YakimaTankDiagnosticTarget target = YakimaTankDiagnosticNavigation.Resolve(settings, entry.Diagnostic, place);
            _messages.Clear();
            if (YakimaTankFieldLabels.StepOf(target.Row) != null)
            {
                OpenRow(target.Step, target.Row);
                return;
            }

            _rebindMatchesOpen = true;
            SelectStep(target.Step);
            Mark(target.Row);
        }
    }
}
