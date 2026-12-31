using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 手順 1 の部位の欄と、識別子で行を探す入口。候補の計算は YakimaTankPartCandidates、書き込みは YakimaTankPartFields に任せる。
    /// </summary>
    public sealed partial class YakimaTankSetupWindow
    {
        private static readonly Color UnresolvedColor = new Color(1f, 0.6f, 0.6f);
        private static readonly Color MarkedColor = new Color(1f, 0.75f, 0.2f, 0.3f);

        private YakimaTankPartCandidates _parts;
        private GameObject _partsModel;
        private Vector3 _partsRotation;
        private Hash128 _partsHash;
        private readonly Dictionary<string, (IReadOnlyList<YakimaTankPartInfo> Parts, string Note)> _toAdd =
            new Dictionary<string, (IReadOnlyList<YakimaTankPartInfo> Parts, string Note)>();

        private readonly Dictionary<string, (IReadOnlyList<(YakimaTankPartInfo Info, string Reason)> Options, string Note)> _recommended =
            new Dictionary<string, (IReadOnlyList<(YakimaTankPartInfo Info, string Reason)> Options, string Note)>();

        // 行の左右の余白とスクロールバー。足りないと、欄で切れたのに全文が出ない幅ができるので、多めに取る。
        private const float RowMargin = 32f;

        // 描いた欄の文字と位置、Layout で決めた全文（収まれば null）と欄の幅の見積もり、描いた全文の位置。
        private readonly Dictionary<string, (string Text, Rect Field)> _shownPaths = new Dictionary<string, (string Text, Rect Field)>();
        private readonly Dictionary<string, (string Text, float Room)> _fullPaths = new Dictionary<string, (string Text, float Room)>();
        private readonly Dictionary<string, Rect> _fullPathRects = new Dictionary<string, Rect>();

        // 確かめているだけの部位。割り当てるまで設定には書かない。
        private string _checkField;
        private Transform _checked;
        private string _checkPath = string.Empty;
        private string _checkError;

        private string _identifier = string.Empty;
        private string _marked;
        private bool _revealMarked;

        /// <summary>手順 1 の部位の欄を描いたことがある（テストが、描かずに通っていないことを確かめる）。</summary>
        internal bool HasDrawnParts { get; private set; }

        private void DrawModelStep(SerializedObject serialized)
        {
            DrawSection(serialized, "モデル", YakimaTankFieldLabels.In(YakimaTankSetupStep.Model).Where(field => field.Section == "モデル"));

            var model = serialized.FindProperty(nameof(Settings.modelPrefab)).objectReferenceValue as GameObject;
            if (model == null)
            {
                EditorGUILayout.HelpBox("元のモデルを選ぶと、部位を選べます。", MessageType.Info);
                return;
            }

            UpdateParts(model, serialized.FindProperty(nameof(Settings.modelRotation)).vector3Value);
            HasDrawnParts = true;

            // 半径で中身が変わる候補と部位の欄より上に、いつも出す。下に置くか、要るときだけ出すと、入力の途中で欄からフォーカスが外れる。
            DrawField(serialized.FindProperty(nameof(Settings.wheelRadius)));
            EditorGUILayout.LabelField("左右のすべての転輪に使う、手順 2 と同じ値です。0 なら転輪のメッシュから求めます。メッシュのない転輪があるときは入れてください。", EditorStyles.wordWrappedMiniLabel);
            DrawRebind(serialized, model);
            DrawBulk(serialized);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("必須の部位（モデルの階層から選ぶ）", EditorStyles.boldLabel);
            DrawPart(serialized.FindProperty(nameof(Settings.body)), nameof(Settings.body), model);
            DrawFirstTurret(serialized.FindProperty(nameof(Settings.turrets)), model);
            DrawPartList(serialized.FindProperty(nameof(Settings.leftWheels)), model, YakimaTankPartSide.Left);
            DrawPartList(serialized.FindProperty(nameof(Settings.rightWheels)), model, YakimaTankPartSide.Right);

            // モデルを入れたときには拾わず、押したときだけ拾う。セットアップ画面 SPEC の「候補は押したときだけ入る」
            // （0.1.0 からの「対応を自動で推測しない」）を守るため。
            if (GUILayout.Button(new GUIContent("左右の転輪をモデルの階層から拾う",
                    $"{YakimaTankWheelPicker.RootName} の左右のサスペンションの下か、{YakimaTankWheelPicker.LeftRootName}・{YakimaTankWheelPicker.RightRootName} の直下の転輪を、階層の順で入れます。今の左右の転輪は置き換わります。")))
            {
                serialized.ApplyModifiedProperties();
                PickWheels();
                serialized.Update();
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("見た目の部位（任意）", EditorStyles.boldLabel);
            DrawPartList(serialized.FindProperty(nameof(Settings.leftExtraWheels)), model, YakimaTankPartSide.Left);
            DrawPartList(serialized.FindProperty(nameof(Settings.rightExtraWheels)), model, YakimaTankPartSide.Right);

            YakimaTankTrackTargetCandidate[] tracks = YakimaTankTrackClipSetup.Candidates(TrackTargets(model));
            DrawTrackTarget(serialized.FindProperty(nameof(Settings.leftTrackTarget)), tracks);
            DrawTrackTarget(serialized.FindProperty(nameof(Settings.rightTrackTarget)), tracks);
        }

        /// <summary>モデルの調べ直し。描くたびに全階層の範囲を求めると重いので、モデル・向きの補正・アセットの中身が変わったときだけにする。</summary>
        private void UpdateParts(GameObject model, Vector3 rotation)
        {
            bool changed = _parts == null || _partsModel != model || _partsRotation != rotation;
            if (!changed && Event.current.type != EventType.Layout)
            {
                return;
            }

            Hash128 hash = AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(model));
            if (!changed && hash == _partsHash)
            {
                return;
            }

            if (_partsModel != model)
            {
                _checkField = null;
            }

            _parts = new YakimaTankPartCandidates(model, rotation);
            _partsModel = model;
            _partsRotation = rotation;
            _partsHash = hash;
        }

        /// <summary>固定 1 組（砲塔のリストの要素 0）の欄。2 組目以降は Inspector で整理する。</summary>
        private void DrawFirstTurret(SerializedProperty turrets, GameObject model)
        {
            SerializedProperty first = turrets.arraySize > 0 ? turrets.GetArrayElementAtIndex(0) : null;
            DrawPart(first?.FindPropertyRelative(nameof(YakimaTankTurretEntry.turret)), YakimaTankSetupValidator.TurretField, model);
            using (new EditorGUI.DisabledScope(first == null))
            {
                DrawPart(first?.FindPropertyRelative(nameof(YakimaTankTurretEntry.barrel)), YakimaTankSetupValidator.BarrelField, model);
                DrawPart(first?.FindPropertyRelative(nameof(YakimaTankTurretEntry.muzzle)), YakimaTankSetupValidator.MuzzleField, model, "（任意）");
            }

            DrawMuzzleFixes(turrets.serializedObject);
            DrawMuzzleSource();
            if (turrets.arraySize > 1)
            {
                EditorGUILayout.HelpBox($"砲塔が {turrets.arraySize} 組あります。ここで編集するのは 1 組目だけです。残す組は、設定アセットの Inspector で整理してください（自動では消しません）。", MessageType.Warning);
            }
        }

        /// <summary>砲口をどこから採るかと、その位置。使えない指定のときは、代わりの位置を見せない（生成もしないため）。</summary>
        private void DrawMuzzleSource()
        {
            // 使えない理由は、共通の検証の結果を砲身・砲口の行の下に出している。
            Transform barrel = settings.FirstTurret?.barrel;
            if (YakimaTankMuzzle.Problem(settings) != null || _parts.Find(barrel) == null ||
                !YakimaTankMuzzle.TryLocate(barrel, settings.FirstTurret.muzzle, _parts.ToVehicle, out Vector3 position, out YakimaTankMuzzleSource source))
            {
                return;
            }

            EditorGUILayout.LabelField($"砲口の位置：{YakimaTankMuzzle.Text(source)}{Text(position)}", EditorStyles.wordWrappedMiniLabel);
        }

        /// <summary>砲口が砲身の下にない Error の直し方。押したときだけ反映し、選べない直し方はボタンの代わりに理由を出す。</summary>
        private void DrawMuzzleFixes(SerializedObject serialized)
        {
            foreach (YakimaTankMuzzleFix fix in _muzzleFixes)
            {
                string title = fix.Field == YakimaTankSetupValidator.BarrelField ? "共通の親を砲身にする" : "砲口の指定を外す";
                EditorGUILayout.LabelField($"直し方「{title}」：{fix.Problem ?? fix.Effect}", EditorStyles.wordWrappedMiniLabel);
                if (fix.Problem != null)
                {
                    continue;
                }

                if (GUILayout.Button(new GUIContent(fix.Part == null ? title : $"共通の親 {fix.Part.name} を砲身にする", "Undo で戻せます。")))
                {
                    serialized.ApplyModifiedProperties();
                    ShowAssignError(fix.Field, YakimaTankMuzzle.Apply(settings, fix));
                    serialized.Update();

                    // モデルの階層だけが変わって断ったときは、設定が同じなので、次の描画でも古い直し方が残る。
                    _diagnosticsJson = null;
                    Repaint();
                }

                RecordRow(OfferRow(fix.Field), GUILayoutUtility.GetLastRect());
            }
        }

        private static string Text(Vector3 position)
        {
            return $"x {position.x:0.###}・y {position.y:0.###}・z {position.z:0.###} m（車両のルートから）";
        }

        /// <summary>部位 1 つの行。property が null なのは、砲塔のリストがまだ空のとき。</summary>
        private void DrawPart(SerializedProperty property, string field, GameObject model, string mark = null)
        {
            if (DrawPartRow(property, field, model, mark))
            {
                property.objectReferenceInstanceIDValue = 0;
            }

            DrawRowDiagnostics(field);
            DrawRecommendation(field);
            DrawCheck(field, model);
        }

        /// <summary>空の欄に薦める部位と理由。押したときだけ入れる。</summary>
        private void DrawRecommendation(string field)
        {
            // 描く途中で欄が埋まっても行数が変わらないよう、Layout で決めた内容を使う。
            if (Event.current.type == EventType.Layout || !_recommended.ContainsKey(field))
            {
                _recommended[field] = YakimaTankPartFields.CurrentId(settings, field) == 0 ? _parts.Recommend(field, settings) : (new (YakimaTankPartInfo, string)[0], null);
            }

            (IReadOnlyList<(YakimaTankPartInfo Info, string Reason)> options, string note) = _recommended[field];
            if (options.Count > 1)
            {
                EditorGUILayout.LabelField($"候補が {options.Count} 個あり、1 つに決まりません。理由を比べて選んでください。", EditorStyles.wordWrappedMiniLabel);
            }

            int shown = Mathf.Min(options.Count, YakimaTankPartCandidates.ShownOptions);
            for (int index = 0; index < shown; index++)
            {
                (YakimaTankPartInfo info, string reason) = options[index];
                EditorGUILayout.LabelField($"{info.DisplayPath}：{reason}", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button(new GUIContent($"{(options.Count == 1 ? "推奨" : "候補")}の {info.Part.name} を{YakimaTankFieldLabels.Label(field)}に入れる", info.DisplayPath)))
                {
                    AssignParts(settings, field, info.Part);
                }

                RecordRow(OfferRow(field, index), GUILayoutUtility.GetLastRect());
            }

            if (options.Count > shown)
            {
                note = $"ほかの {options.Count - shown} 個は、欄を押すと出る一覧の「候補」にあります。";
            }

            if (note != null)
            {
                EditorGUILayout.LabelField(note, EditorStyles.wordWrappedMiniLabel);
            }
        }

        /// <summary>部位の欄に最後に描いた文字と、欄の幅（テストが、切れていないことを確かめる）。</summary>
        internal (string Text, float Width) ShownPath(string field)
        {
            return (_shownPaths[field].Text, _shownPaths[field].Field.width);
        }

        /// <summary>欄に収まらず、行の下に出しているパスの全文。収まれば null。</summary>
        internal string FullPath(string row)
        {
            return _fullPaths.TryGetValue(row, out (string Text, float Room) path) ? path.Text : null;
        }

        /// <summary>全文を出すかの判断に使った欄の幅と、最後に描いた欄の実際の幅（テストが、見積もりが大きすぎないことを確かめる）。</summary>
        internal (float Estimated, float Actual) FieldRoom(string row)
        {
            return (_fullPaths[row].Room, _shownPaths[row].Field.width);
        }

        /// <summary>最後に描いた全文の大きさ（テストが、折り返した行がすべて入ることを確かめる）。</summary>
        internal Vector2 FullPathSize(string row)
        {
            return _fullPathRects[row].size;
        }

        /// <summary>部位の行の「×」の中央の、画面の中の座標（テストが押す所に使う）。</summary>
        internal Vector2 RemoveButtonOf(string field)
        {
            Rect rect = _shownPaths[field].Field;
            return new Vector2(rect.xMax + 15f, rect.center.y) - scroll + _contentView.position;
        }

        /// <summary>名前と欄を 1 つの部品で描いた直後に呼び、欄の位置を控える。</summary>
        private void RecordLabeledField(string row)
        {
            if (Event.current.type == EventType.Repaint)
            {
                Rect rect = GUILayoutUtility.GetLastRect();

                // 欄は、名前の幅と、Unity が足す 2 px の後から始まる。
                rect.xMin += EditorGUIUtility.labelWidth + 2f;
                _shownPaths[row] = (null, rect);
            }
        }

        /// <summary>前の階層から省き、末尾の部位の名前を残す。部位の名前だけでも収まらなければ、名前は省かない。</summary>
        internal static string ShortenPath(string path, float width, Func<string, float> measure)
        {
            string shown = path;
            for (int slash = path.IndexOf('/'); slash >= 0 && measure(shown) > width; slash = path.IndexOf('/', slash + 1))
            {
                shown = "…" + path.Substring(slash);
            }

            return shown;
        }

        /// <summary>
        /// 欄に収まらないパスの全文を、行の下に折り返して出す。<paramref name="buttons"/> は、欄の右に並ぶ部品の幅。
        /// 行の数が途中で変わらないよう、出すかどうかは Layout で、ウィンドウの幅から決める（Layout の中では欄の実際の幅が分からない）。
        /// </summary>
        private void DrawFullPath(string row, string path, GUIStyle style, float buttons)
        {
            if (Event.current.type == EventType.Layout || !_fullPaths.ContainsKey(row))
            {
                float width = _contentWidth - _labelWidth - buttons - RowMargin;
                _fullPaths[row] = (style.CalcSize(new GUIContent(path)).x > width ? path : null, width);
            }

            string full = _fullPaths[row].Text;
            if (full == null)
            {
                return;
            }

            // 字下げしたまま描くと、折り返しの高さが字下げの前の幅で決まり、最後の行が切れる。
            using (new EditorGUI.IndentLevelScope(-EditorGUI.indentLevel))
            {
                EditorGUILayout.LabelField(full, EditorStyles.wordWrappedMiniLabel);
                if (Event.current.type == EventType.Repaint)
                {
                    _fullPathRects[row] = EditorGUI.IndentedRect(GUILayoutUtility.GetLastRect());
                }
            }

            RecordRow(row.Substring(row.IndexOf(':') + 1), GUILayoutUtility.GetLastRect());
        }

        /// <summary>× が押されたら true。</summary>
        private bool DrawPartRow(SerializedProperty property, string field, GameObject model, string mark = null)
        {
            (string text, bool unresolved) = property == null ? ("(なし)", false) : YakimaTankPartFields.Describe(property, model);
            GUIStyle style = GUI.skin.GetStyle("MiniPullDown");
            bool removed;
            using (var row = new EditorGUILayout.HorizontalScope())
            {
                MarkRow(field, row.rect);
                GUIContent label = YakimaTankFieldLabels.Content(field, property?.tooltip);
                label.text += mark;
                Rect rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), label);
                Color before = GUI.color;
                GUI.color = unresolved ? UnresolvedColor : before;
                string shown = text;
                if (Event.current.type == EventType.Repaint)
                {
                    // 今のモデルにない参照は、先頭の理由を残す。
                    shown = unresolved ? text : ShortenPath(text, rect.width, path => style.CalcSize(new GUIContent(path)).x);
                    _shownPaths[field] = (shown, rect);
                }

                GUI.SetNextControlName(field);
                if (EditorGUI.DropdownButton(rect, new GUIContent(shown, text), FocusType.Keyboard, style))
                {
                    OpenPicker(rect, field, AssignTo(field));
                }

                GUI.color = before;
                using (new EditorGUI.DisabledScope(property == null || (property.objectReferenceInstanceIDValue == 0 && !field.EndsWith("]"))))
                {
                    removed = GUILayout.Button(new GUIContent("×", "この割り当てを外します。Undo で戻せます。"), GUILayout.Width(24f));
                }

                if (GUILayout.Button("…", GUILayout.Width(24f)))
                {
                    ShowPartMenu(field, property?.objectReferenceValue as Transform, true);
                }
            }

            DrawFullPath(field, text, style, 48f);
            return removed;
        }

        private void DrawPartList(SerializedProperty list, GameObject model, YakimaTankPartSide side)
        {
            string field = list.propertyPath;
            GUIContent title = YakimaTankFieldLabels.Content(field, list.tooltip);
            title.text += $"（{list.arraySize}）";
            using (var row = new EditorGUILayout.HorizontalScope())
            {
                MarkRow(field, row.rect);
                EditorGUILayout.LabelField(title);
                Rect rect = GUILayoutUtility.GetRect(new GUIContent("＋"), EditorStyles.miniButton, GUILayout.Width(24f));
                if (GUI.Button(rect, new GUIContent("＋", "階層から選んで、末尾に足します。")))
                {
                    OpenPicker(rect, field, AssignTo(field));
                }

                if (GUILayout.Button("…", GUILayout.Width(24f)))
                {
                    ShowPartMenu(field, null, true);
                }
            }

            DrawRowDiagnostics(field);
            DrawCheck(field, model);
            using (new EditorGUI.IndentLevelScope())
            {
                for (int index = 0; index < list.arraySize; index++)
                {
                    string element = $"{field}[{index}]";
                    if (DrawPartRow(list.GetArrayElementAtIndex(index), element, model))
                    {
                        // 確かめている欄の番号がずれて、別の行に出るのを防ぐ。
                        _checkField = null;
                        YakimaTankPartFields.RemoveElement(list, index);
                        break;
                    }

                    DrawRowDiagnostics(element);
                    DrawCheck(element, model);
                }
            }

            // 理由の行は出たり消えたりする。描く途中で別の列に入れても行数が変わらないよう、Layout で決めた内容を使う。
            if (Event.current.type == EventType.Layout || !_toAdd.ContainsKey(field))
            {
                _toAdd[field] = _parts.ToAdd(field, settings);
            }

            (IReadOnlyList<YakimaTankPartInfo> candidates, string note) = _toAdd[field];
            if (candidates.Count > 0)
            {
                EditorGUILayout.LabelField($"入れる候補（前から順）：{string.Join("、", candidates.Select(info => info.DisplayPath))}", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button($"候補から{YakimaTankPartCandidates.Text(side)}に {candidates.Count} 個入れる"))
                {
                    AssignParts(settings, field, candidates.Select(info => info.Part).ToArray());
                }

                RecordRow(OfferRow(field), GUILayoutUtility.GetLastRect());
            }

            if (note != null)
            {
                EditorGUILayout.LabelField(note, EditorStyles.wordWrappedMiniLabel);
            }
        }

        private void DrawTrackTarget(SerializedProperty property, YakimaTankTrackTargetCandidate[] tracks)
        {
            string field = property.propertyPath;
            var options = new YakimaTankReferenceChoices(property, tracks.Select(track => (Object)track.Renderer).ToArray(),
                tracks.Select(track => track.BindingPath).ToArray(), TrackTargetNone);
            using (var row = new EditorGUILayout.HorizontalScope())
            {
                MarkRow(field, row.rect);
                Color before = GUI.color;
                GUI.color = options.IsUnresolved ? UnresolvedColor : before;
                GUI.SetNextControlName(field);
                options.Assign(property,EditorGUILayout.Popup(YakimaTankFieldLabels.Content(field, property.tooltip), options.Index,
                    options.Options.Select(option => new GUIContent(option)).ToArray()));
                GUI.color = before;
                RecordLabeledField(field);
                if (GUILayout.Button("…", GUILayout.Width(24f)))
                {
                    var renderer = property.objectReferenceValue as Renderer;
                    ShowPartMenu(field, renderer == null ? null : renderer.transform, false);
                }
            }

            DrawFullPath(field, options.Options[options.Index], EditorStyles.popup, 24f);
            DrawRowDiagnostics(field);
        }

        private void ShowPartMenu(string field, Transform part, bool canCheck)
        {
            var menu = new GenericMenu();
            menu.AddItem(CopyLabel(field), false, () => EditorGUIUtility.systemCopyBuffer = field);

            // ルート自身のパスは空文字で、貼り付けても照合できない。
            string path = part == null ? string.Empty : YakimaTankModelPaths.GetPath(part, part.root);
            var copyPath = new GUIContent("階層パスをコピー");
            if (path.Length == 0)
            {
                menu.AddDisabledItem(copyPath);
            }
            else
            {
                menu.AddItem(copyPath, false, () => EditorGUIUtility.systemCopyBuffer = path);
            }

            if (canCheck)
            {
                menu.AddItem(new GUIContent("部位を確かめる（割り当てない）"), false, () =>
                {
                    OpenCheck(field, part);
                    Repaint();
                });
            }

            menu.ShowAsContext();
        }

        private static GUIContent CopyLabel(string field)
        {
            return new GUIContent($"識別子をコピー（{field}）");
        }

        /// <summary>部位の行のほかは、項目の名前の右クリックのメニューから識別子をコピーできるようにする。</summary>
        private static void AddCopyIdentifier(GenericMenu menu, SerializedProperty property)
        {
            if (property.serializedObject.targetObject is Settings)
            {
                string field = YakimaTankPartFields.NameOf(property);
                menu.AddItem(CopyLabel(field), false, () => EditorGUIUtility.systemCopyBuffer = field);
            }
        }

        private void OpenPicker(Rect rect, string field, Action<Transform> selected)
        {
            new YakimaTankPartPicker(_parts.Choices(field, settings), _parts.Parts, selected).Show(rect);
        }

        /// <summary>選んだ部位を、一覧を開いたときの設定に書く。選ぶ間にウィンドウの設定が替わっても、別の設定には書かない。</summary>
        private Action<Transform> AssignTo(string field)
        {
            Settings target = settings;
            int before = YakimaTankPartFields.CurrentId(target, field);
            return part =>
            {
                string error = EditorApplication.isPlayingOrWillChangePlaymode ? "Play 中は設定を変えられません。"
                    : YakimaTankPartFields.CurrentId(target, field) != before ? "選ぶ間に欄の中身が変わりました。選び直してください。"
                    : null;
                if (error == null)
                {
                    AssignParts(target, field, part);
                    return;
                }

                ShowAssignError(field, error);
                Repaint();
            };
        }

        private void ShowAssignError(string field, string error)
        {
            _messages.Clear();
            if (error != null)
            {
                _messages.Add($"Error {YakimaTankFieldLabels.Label(field)}: {error}");
            }
        }

        private void AssignParts(Settings target, string field, params Transform[] parts)
        {
            ShowAssignError(field, YakimaTankPartFields.Assign(target, field, parts));
            Repaint();
        }

        /// <summary>確かめる欄を開く。前に別の行で調べたパスを残すと、その部位をこの行へ割り当ててしまうので、行の値から始める。</summary>
        internal void OpenCheck(string field, Transform part)
        {
            _checkField = field;
            _checkPath = string.Empty;
            YakimaTankPartInfo info = _parts?.Find(part);
            Check(info, part != null && info == null ? "今の参照は、元のモデルの中にありません。" : null);
        }

        private void Check(YakimaTankPartInfo info, string error = null)
        {
            _checked = info?.Part;
            _checkError = error;
            if (info != null)
            {
                _checkPath = info.Path;
            }

            // 入力中の欄は、離れるまで古い文字を見せ続ける。
            GUIUtility.keyboardControl = 0;
        }

        /// <summary>部位を割り当てずに確かめる欄。パスの照合と、候補に含めた・外した理由を見せる。</summary>
        private void DrawCheck(string field, GameObject model)
        {
            if (_checkField != field)
            {
                return;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"{YakimaTankFieldLabels.Label(field)}：部位を確かめる（割り当てるまで設定は変わりません）", EditorStyles.wordWrappedMiniLabel);
                _checkPath = EditorGUILayout.TextField(new GUIContent("階層パス", "モデルのルートからの完全なパス。同名の兄弟は Wheel[0] のように番号で区別します。"), _checkPath);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("パスを照合"))
                    {
                        _parts.TryFind(_checkPath, out YakimaTankPartInfo found, out string error);
                        Check(found, error);
                    }

                    Rect rect = GUILayoutUtility.GetRect(new GUIContent("階層から選ぶ"), GUI.skin.button);
                    if (GUI.Button(rect, "階層から選ぶ"))
                    {
                        OpenPicker(rect, field, part =>
                        {
                            Check(_parts.Find(part));
                            Repaint();
                        });
                    }

                    if (GUILayout.Button("閉じる"))
                    {
                        _checkField = null;
                    }
                }

                if (_checkError != null)
                {
                    EditorGUILayout.HelpBox(_checkError, MessageType.Warning);
                }

                YakimaTankPartInfo info = _parts.Find(_checked);
                if (info != null)
                {
                    DrawCheckResult(info, field);
                }
            }
        }

        private void DrawCheckResult(YakimaTankPartInfo info, string field)
        {
            IReadOnlyList<string> assigned = YakimaTankPartCandidates.AssignedFields(info.Part, settings);
            (bool isCandidate, string reason) = _parts.Explain(info, field, settings);
            string ratio = _parts.Width > 0f ? $"モデルの幅の {Mathf.Abs(info.Center.x) / _parts.Width * 100f:0.#}%" : "モデルの幅は 0";
            EditorGUILayout.LabelField(string.Join("\n",
                $"部位：{info.DisplayPath}",
                $"名前から見た区分：{YakimaTankPartCandidates.Text(info.Kind)}",
                $"横位置：{YakimaTankPartCandidates.Text(info.Side)}（x {info.Center.x:0.###} m、{ratio}。{YakimaTankPartCandidates.CenterRatio * 100f:0}% までは中央）",
                $"メッシュ：{(info.HasMesh ? "あり" : "なし（Transform の位置で測りました）")}",
                $"割り当て済みの欄：{(assigned.Count == 0 ? "なし" : string.Join("・", assigned.Select(YakimaTankFieldLabels.Label)))}",
                $"この欄の候補：{(isCandidate ? "含む" : "含まない")}（{reason}）"), EditorStyles.wordWrappedMiniLabel);
            if (GUILayout.Button("この部位を割り当てる"))
            {
                AssignParts(settings, field, info.Part);
            }
        }

        private void PickWheels()
        {
            SettingsWriteResult result = YakimaTankSettingsWriter.Write(AssetDatabase.GetAssetPath(settings), new SettingsRequest { PickWheels = true });
            _messages.Clear();
            _messages.AddRange(result.Errors.Select(error => "Error " + error));
            _messages.AddRange(result.Notes);
        }

        /// <summary>識別子の行へ移る欄。AI やほかの人から受け取った名前で、該当する行を開く。</summary>
        private void DrawIdentifierSearch()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                _identifier = EditorGUILayout.TextField(new GUIContent("識別子", "変数名（例：mass・leftWheels[1]・turrets[0].barrel）の行へ移ります。識別子は、部位の行の「…」か、項目の名前の右クリックでコピーできます。"), _identifier);
                if (GUILayout.Button("移動", GUILayout.Width(80f)))
                {
                    GoTo(_identifier.Trim());
                }
            }
        }

        /// <summary>識別子の行がある手順を開き、行に印を付ける。見つからなければ、手順を変えずに理由を出す。</summary>
        internal bool GoTo(string identifier)
        {
            _messages.Clear();
            if (!YakimaTankFieldLabels.TryLocate(new SerializedObject(settings), identifier, out YakimaTankSetupStep found, out string error))
            {
                _messages.Add("Error " + error);
                return false;
            }

            OpenRow(found, identifier);
            return true;
        }

        /// <summary>手順を開き、設定の項目の行へ移る。手順を受け取るのは、転輪の半径の行が手順 1 と 2 の両方にあるため。</summary>
        private void OpenRow(YakimaTankSetupStep target, string row)
        {
            SelectStep(target);
            if (target == YakimaTankSetupStep.Model && settings.modelPrefab == null &&
                row != nameof(Settings.modelPrefab) && row != nameof(Settings.modelRotation))
            {
                _messages.Add($"「{row}」の行は、元のモデルを選ぶと出ます。");
                Repaint();
                return;
            }

            Mark(row == nameof(Settings.turrets) ? YakimaTankSetupValidator.TurretField : row);
        }

        /// <summary>今の手順の行に印を付け、次に描くときにその位置まで送り、欄にフォーカスする。</summary>
        private void Mark(string row)
        {
            _marked = row;
            _selectedRow = row;
            _revealMarked = true;
            _focusRow = row;
            Repaint();
        }

        /// <summary>今の行の印。</summary>
        internal string Marked => _marked;

        /// <summary>識別子で探した行に色を付け、初めて描くときにその位置まで送る。行の部品より先に呼ぶ。</summary>
        private void MarkRow(string field, Rect row)
        {
            RecordRow(field, row);
            if (field != _marked || Event.current.type != EventType.Repaint)
            {
                return;
            }

            EditorGUI.DrawRect(row, MarkedColor);
            if (_revealMarked)
            {
                _revealMarked = false;
                scroll.y = Mathf.Max(0f, row.y - 40f);
                Repaint();
            }
        }
    }
}
