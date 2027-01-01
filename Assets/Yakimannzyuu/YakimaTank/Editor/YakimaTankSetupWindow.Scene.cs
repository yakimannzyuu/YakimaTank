using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.Udon;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 見えている欄・選んでいる欄と、Scene の線の連動。形は YakimaTankVehicleShape、描画は YakimaTankSetupSceneView、対象の車両は YakimaTankPlayTargets に任せる。
    /// 描くだけでは、設定・シーン・アセットに何も書かない。
    /// </summary>
    public sealed partial class YakimaTankSetupWindow
    {
        // 線を描くのは、最後に操作した画面だけ。複数の画面が別々の設定の線を重ねると、どちらの線か分からなくなる。
        private static YakimaTankSetupWindow s_sceneOwner;

        [SerializeField] private YakimaTankPlayTargets targets = new YakimaTankPlayTargets();
        private readonly YakimaTankSetupSceneView _scene = new YakimaTankSetupSceneView();

        // 直前に描いた行。位置は、中身のスクロール領域の中の座標。
        private readonly List<(string Row, Rect Rect)> _rows = new List<(string, Rect)>();
        private Rect _contentView;
        private float _contentWidth;
        private float _labelWidth;

        // 次に描いた後でフォーカスする行と、名前を押している行。
        [NonSerialized] private string _focusRow;
        [NonSerialized] private (string Row, Vector2 Mouse) _pressedLabel;

        [NonSerialized] private string _selectedRow;
        [NonSerialized] private string _hoverRow;
        [NonSerialized] private string _focusedName = string.Empty;
        [NonSerialized] private bool _hidden;

        [NonSerialized] private YakimaTankVehicleShape _shape;

        // 形に使う値（null なら必ず作り直す）と、それを求めたときの設定の全部の値。
        [NonSerialized] private string _shapeInput;
        [NonSerialized] private string _shapeJson;
        [NonSerialized] private YakimaTankPartCandidates _shapeParts;
        private readonly Dictionary<(string Row, Transform Part), YakimaTankShapeLine> _candidateLines = new Dictionary<(string, Transform), YakimaTankShapeLine>();
        private readonly Dictionary<string, Transform[]> _choices = new Dictionary<string, Transform[]>();
        [NonSerialized] private YakimaTankShapeLine _appliedSeat;
        [NonSerialized] private object _appliedSeatInput;

        // 仮の基準。Play の往復と再読込で、線が別の所へ飛ばないように残す。
        [SerializeField] private bool hasPivot;
        [SerializeField] private Vector3 pivot;
        [SerializeField] private Settings pivotSettings;
        private readonly Dictionary<UdonBehaviour, float> _vehicleSizes = new Dictionary<UdonBehaviour, float>();
        [NonSerialized] private (int Version, int Scans) _vehicleSizesInput;

        [NonSerialized] private string _sceneStatus = string.Empty;
        [NonSerialized] private string _sceneProblem;
        [NonSerialized] private string _shownSceneProblem;
        [NonSerialized] private string _targetText = string.Empty;
        [NonSerialized] private bool _targetMissing;

        internal YakimaTankPlayTargets Targets => targets;

        internal YakimaTankSetupSceneView SceneLines => _scene;

        /// <summary>Scene の線の場所と対象の説明。</summary>
        internal string SceneStatus => _sceneStatus;

        /// <summary>選んでいる欄の線を出せない理由。なければ null。</summary>
        internal string SceneProblem => _sceneProblem;

        /// <summary>線の形を作り直した回数（描き直しだけでは作り直さないことを、テストで確かめる）。</summary>
        internal int ShapeBuilds { get; private set; }

        /// <summary>Play 中の作業値（テストが、保存せずに変える）。</summary>
        internal Settings WorkingValues => _working.For(settings);

        private void ConnectScene()
        {
            wantsMouseEnterLeaveWindow = true;
            TakeScene();
            SceneView.duringSceneGui += OnSceneGui;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;

            // 再読込の途中では、シーンと U# の部品がまだ揃っていないことがある。
            EditorApplication.delayCall += ResolveTarget;
        }

        /// <summary>
        /// 控えたパスから、対象の車両を選び直す。次に描くときまで待つと、画面が隠れている間に選んだ車両が消えたとき、
        /// 番号を継いだ別の車両を選んでしまう。
        /// </summary>
        private void ResolveTarget()
        {
            if (this != null && settings != null)
            {
                targets.Refresh(settings, _outputVersion);
            }
        }

        private void DisconnectScene()
        {
            targets.Remember();
            SceneView.duringSceneGui -= OnSceneGui;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.delayCall -= ResolveTarget;
            if (s_sceneOwner == this)
            {
                s_sceneOwner = null;
            }

            _scene.Clear();
            SceneView.RepaintAll();
        }

        /// <summary>線を描く画面を、この画面にする。</summary>
        private void TakeScene()
        {
            if (s_sceneOwner != this)
            {
                s_sceneOwner = this;
                SceneView.RepaintAll();
            }
        }

        private void OnBecameInvisible()
        {
            _hidden = true;
            SceneView.RepaintAll();
        }

        private void OnBecameVisible()
        {
            _hidden = false;
            SceneView.RepaintAll();
        }

        internal void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode)
            {
                targets.Remember();
            }
            else if (change == PlayModeStateChange.EnteredPlayMode || change == PlayModeStateChange.EnteredEditMode)
            {
                targets.Reconnect();
                ResolveTarget();
            }

            ChangePlayPanel(change);
            _shapeInput = null;
            _scene.Clear();
            Repaint();
        }

        /// <summary>この画面が、今 Scene に線を描くか。</summary>
        internal bool DrawsScene
        {
            get
            {
                if (s_sceneOwner == null)
                {
                    // 最後に操作した画面が閉じた後は、残っている画面が引き継ぐ。
                    s_sceneOwner = this;
                }

                return s_sceneOwner == this && !_hidden && settings != null && YakimaTankSetupSceneView.Enabled &&
                       EditorApplication.isPlaying == EditorApplication.isPlayingOrWillChangePlaymode;
            }
        }

        private void OnSceneGui(SceneView view)
        {
            if (DrawsScene)
            {
                _scene.Draw();
            }
        }

        private void ClearScene()
        {
            _shape = null;
            _shapeInput = null;
            _scene.Clear();
        }

        /// <summary>対象・形・場所の更新。Layout だけで行う。形を作り直すのは、形に使う設定の値・モデル・素材が変わったときだけ。</summary>
        private void UpdateScene()
        {
            // 手順 8 には空間と対応する欄がなく、描くたびにシーンの車両を調べる。マウスを動かすだけで調べ続けないようにする。
            wantsMouseMove = ShowsPlay || step != YakimaTankSetupStep.Output;
            targets.Refresh(settings, _outputVersion);
            _targetMissing = targets.Current == null;
            _targetText = _targetMissing ? targets.Problem : "調整する車両：" + targets.Current.Label;
            if (EditorApplication.isPlaying)
            {
                // 線の形より先に合わせる。後にすると、設定が外から変わった直後に、古い作業値の線を描く。
                UpdatePlay(true);
            }

            _shownSceneProblem = _sceneProblem;
            if (!YakimaTankSetupSceneView.Enabled)
            {
                ClearScene();
                _sceneStatus = "線はオフです。";
                return;
            }

            UpdateShape(EditorApplication.isPlaying ? _working.For(settings) : settings);
            _sceneStatus = UpdateBasis();
        }

        private void UpdateShape(Settings values)
        {
            if (settings.modelPrefab == null || !YakimaTankVehicleShape.IsFinite(settings.modelRotation))
            {
                _shape = null;
                _shapeInput = null;
                return;
            }

            UpdateParts(settings.modelPrefab, settings.modelRotation);
            string json = EditorApplication.isPlaying ? EditorJsonUtility.ToJson(values) : _diagnosticsJson;
            bool sameParts = _shapeInput != null && _shapeParts == _parts;
            if (sameParts && _shapeJson == json)
            {
                return;
            }

            // 音量などを動かす間に、全部の部位のメッシュを調べ直さない。
            string input = YakimaTankVehicleShape.InputOf(values);
            _shapeJson = json;
            if (sameParts && _shapeInput == input)
            {
                return;
            }

            _shapeInput = input;
            _shapeParts = _parts;
            _shape = new YakimaTankVehicleShape(values, _parts);
            _candidateLines.Clear();
            _choices.Clear();
            ShapeBuilds++;
        }

        /// <summary>線の場所を決め、その説明を返す。</summary>
        private string UpdateBasis()
        {
            if (_shape == null)
            {
                _appliedSeat = null;
                _scene.Clear();
                return settings.modelPrefab == null ? "元のモデルを選ぶと、Scene に線が出ます。" : "向きの補正の入力を確認してください。線を算出できません。";
            }

            YakimaTankPlayTarget target = targets.Current;
            if (target != null && MatchesOutput())
            {
                _scene.PlaceOnVehicle(_shape, target.Vehicle, _outputVersion);
                UpdateAppliedSeat(target.Vehicle);
                return EditorApplication.isPlaying ? "線の場所：配置車。線は Play の作業値で、適用前の座席は破線です。" : "線の場所：配置車";
            }

            _appliedSeat = null;

            // Play 中に対象がなければ、何も描かない。仮の線を出すと、調整中の車両の線と取り違える。
            if (EditorApplication.isPlaying && target == null)
            {
                _scene.Clear();
                return "線の場所：なし。" + targets.Problem;
            }

            UpdatePivot();
            (Vector3 position, Quaternion rotation) = YakimaTankSetupSceneView.PreviewPose(settings, hasPivot ? pivot : Vector3.zero, SizeOf(_shape.Outline),
                targets.SceneVehicles.Select(vehicle => (vehicle.transform.position, vehicle.transform.rotation, VehicleSize(vehicle))).ToArray());
            _scene.PlaceOnPreview(_shape, position, rotation);
            return (hasPivot ? string.Empty : "Scene ビューを開くと、線が出ます。") + "線の場所：仮表示（実際の配置ではありません）。" + (target == null ? targets.Problem : $"出力が「{Text(_output)}」なので、配置車には重ねません。");
        }

        /// <summary>
        /// 選んだ車両に線を重ねてよいか。Play 中に作業値を設定へ保存すると出力は古くなるが、変わったのが Play で動かせる値だけなら
        /// 車両の部位は同じなので、調整の途中で線を車両から離さない。
        /// </summary>
        private bool MatchesOutput()
        {
            return _output.State == YakimaTankOutputState.Current ||
                   (EditorApplication.isPlaying && _output.State == YakimaTankOutputState.Outdated && _output.Changes.Count > 0 && _output.Changes.All(PlayFields.Contains));
        }

        /// <summary>Play 中の車両が今使っている座席のずらしが、作業値と違うときだけ、両方の線を出す。</summary>
        private void UpdateAppliedSeat(UdonBehaviour vehicle)
        {
            UdonBehaviour seat = EditorApplication.isPlaying ? YakimaTankRuntimeValues.FindBehaviour(vehicle.gameObject, typeof(YakimaTankSeat)) : null;
            if (seat == null || !(seat.GetProgramVariable(nameof(YakimaTankSeat.seatOffset)) is Vector3 applied) || applied == _working.For(settings).seatOffset)
            {
                _appliedSeat = null;
                return;
            }

            object input = (_shape, applied);
            if (_appliedSeat == null || !input.Equals(_appliedSeatInput))
            {
                _appliedSeatInput = input;
                _appliedSeat = _shape.SeatAt(applied, "車両の今の座席");
            }
        }

        /// <summary>配置予定の位置がないときの仮の基準。最初の Scene ビューの注視点を 1 回だけ控え、視点を動かしても付いて行かない。</summary>
        private void UpdatePivot()
        {
            if (pivotSettings != settings)
            {
                pivotSettings = settings;
                hasPivot = false;
            }

            if (!hasPivot && SceneView.sceneViews.Count > 0)
            {
                hasPivot = true;
                pivot = ((SceneView)SceneView.sceneViews[0]).pivot;
            }
        }

        private float VehicleSize(UdonBehaviour vehicle)
        {
            if (_vehicleSizesInput != (_outputVersion, targets.Scans))
            {
                _vehicleSizesInput = (_outputVersion, targets.Scans);
                _vehicleSizes.Clear();
            }

            if (!_vehicleSizes.TryGetValue(vehicle, out float size))
            {
                size = SizeOf(YakimaTankBounds.TryGetLocalBounds(vehicle.transform, vehicle.transform, out Bounds bounds) ? bounds : (Bounds?)null);
                _vehicleSizes.Add(vehicle, size);
            }

            return size;
        }

        private static float SizeOf(Bounds? bounds)
        {
            return bounds == null ? 0f : Mathf.Max(bounds.Value.size.x, bounds.Value.size.z);
        }

        /// <summary>上の帯の、線のオン・オフと対象の車両。Play 中の調整も、ここで選んだ車両に行う。</summary>
        private void DrawSceneBar()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                bool enabled = YakimaTankSetupSceneView.Enabled;
                if (GUILayout.Toggle(enabled, new GUIContent("Scene の線", "見えている欄と選んだ欄に対応する線を、Scene ビューに出します。設定とシーンは変えません。")) != enabled)
                {
                    YakimaTankSetupSceneView.Enabled = !enabled;
                    SceneView.RepaintAll();
                    Repaint();
                }

                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(_scene.Basis == YakimaTankSceneBasis.None))
                {
                    if (GUILayout.Button(new GUIContent("表示位置へ移動", "Scene ビューの視点を、線の場所へ合わせます。"), GUILayout.Width(110f)))
                    {
                        FrameScene();
                    }
                }
            }

            YakimaTankPlayTarget current = targets.Current;
            int index = current == null ? 0 : targets.All.ToList().IndexOf(current) + 1;
            string[] options = targets.All.Select(target => target.Label).Prepend("（未選択）").ToArray();
            int selected = EditorGUILayout.Popup(new GUIContent("対象の車両", "Scene の線と Play 中の調整に使う車両です。この設定の生成 Prefab から置いた車両だけが出ます。"),
                index, options.Select(option => new GUIContent(option)).ToArray());
            if (selected != index)
            {
                SelectTarget(selected == 0 ? null : targets.All[selected - 1].Vehicle);
            }

            // 高さを固定する。マウスの下の行の理由が出入りするたびに中身がずれると、行がマウスから外れて出没を繰り返す。
            // 収まらない分は切れるので、欄を選ぶたびに変わる理由を先に出す（全文はツールチップ）。
            string status = (_shownSceneProblem == null ? string.Empty : _shownSceneProblem + "\n") + _sceneStatus;
            GUIStyle style = EditorStyles.wordWrappedMiniLabel;
            EditorGUILayout.LabelField(new GUIContent(status, status), style, GUILayout.Height(style.lineHeight * (_narrow ? 4 : 3) + style.padding.vertical));
            DrawLine();
        }

        internal void SelectTarget(UdonBehaviour vehicle)
        {
            targets.Select(vehicle);
            Repaint();
        }

        /// <summary>「表示位置へ移動」のボタンの処理。視点を動かすのは、このボタンを押したときだけ。</summary>
        private void FrameScene()
        {
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null && _scene.TryGetWorldBounds(out Bounds bounds))
            {
                view.Frame(bounds, false);
            }
        }

        private void ForgetRows()
        {
            _selectedRow = null;
            _hoverRow = null;
            _focusedName = string.Empty;
        }

        /// <summary>手順の中身を描く前に呼ぶ。</summary>
        private void BeginRows()
        {
            TrackPointer();
            if (Event.current.type == EventType.Repaint)
            {
                _rows.Clear();
            }
        }

        /// <summary>手順の中身（スクロール領域）を描いた直後に呼ぶ。</summary>
        private void EndRows()
        {
            if (Event.current.type == EventType.Repaint)
            {
                _contentView = GUILayoutUtility.GetLastRect();
                FocusPendingRow();
                TrackFocus();
                UpdateSceneLines();
            }
        }

        /// <summary>行の部品より先に、押された行とマウスの下の行を調べる。部品が先にイベントを使うと、どの行かが分からなくなる。</summary>
        private void TrackPointer()
        {
            Event current = Event.current;
            if (current.type == EventType.MouseDown)
            {
                string row = RowAt(current.mousePosition);
                if (row != null)
                {
                    SelectRow(row);
                }

                _pressedLabel = (current.button == 0 ? RowAt(current.mousePosition, true) : null, current.mousePosition);
            }
            else if (current.type == EventType.MouseDrag)
            {
                // 数値の名前は、引くと値が変わる。元の位置へ戻してから離しても、入力は始めない。
                if ((current.mousePosition - _pressedLabel.Mouse).sqrMagnitude > 16f)
                {
                    _pressedLabel = default;
                }
            }
            else if (current.type == EventType.MouseUp)
            {
                // 押したときに入力を始めると名前を引けなくなるので、動かさずに離したときだけにする。
                if (_pressedLabel.Row != null)
                {
                    _focusRow = _pressedLabel.Row;
                    Repaint();
                }

                _pressedLabel = default;
            }
            else if (current.type == EventType.MouseMove || current.type == EventType.MouseLeaveWindow)
            {
                string row = current.type == EventType.MouseMove ? RowAt(current.mousePosition) : null;
                if (row != _hoverRow)
                {
                    _hoverRow = row;
                    UpdateSceneLines();
                }
            }
        }

        /// <summary>その位置の行。onLabel なら、行の名前の上だけ（狭い幅の x・y・z の欄は名前の下の段に並ぶので、1 段目だけを見る）。</summary>
        private string RowAt(Vector2 mouse, bool onLabel = false)
        {
            if (!_contentView.Contains(mouse))
            {
                return null;
            }

            Vector2 point = mouse - _contentView.position + scroll;
            return _rows.FirstOrDefault(row => (onLabel ? new Rect(row.Rect.position, new Vector2(_labelWidth, EditorGUIUtility.singleLineHeight)) : row.Rect).Contains(point)).Row;
        }

        /// <summary>
        /// 移った行か、名前を押した行の欄にフォーカスする。名前を付けた部品を描き終えてからでないと、Unity が部品を見つけられない。
        /// 描いた後は必ず予約を消す。残すと、後で同じ行が出たときに、入力中のほかの欄からフォーカスを奪う。
        /// </summary>
        private void FocusPendingRow()
        {
            string row = _focusRow;
            _focusRow = null;

            if (row == null)
            {
                return;
            }

            SerializedProperty property = new SerializedObject(settings).FindProperty(row);
            bool isText = property != null && (property.propertyType == SerializedPropertyType.Float ||
                                               property.propertyType == SerializedPropertyType.String ||
                                               property.propertyType == SerializedPropertyType.Vector3);

            // 候補・診断の一覧の行には入力欄がなく、輪の列の見出しにはキーボードで選べる部品がない（「＋」と「…」は IMGUI の仕様でフォーカスを受けない）。
            bool isHeading = property != null && property.isArray && !isText;
            if (isHeading || YakimaTankFieldLabels.StepOf(row) == null || (EditorApplication.isPlayingOrWillChangePlaymode && !ShowsPlay))
            {
                // 前の手順の部品の番号が残ると、同じ番号になった別の欄が選ばれる。名前を押しただけのときは、入力中の欄をそのまま残す。
                if (row == _marked)
                {
                    GUIUtility.keyboardControl = 0;
                    EditorGUIUtility.editingTextField = false;
                }

                return;
            }

            GUI.FocusControl(row);
            EditorGUIUtility.editingTextField = isText;
            Repaint();
        }

        /// <summary>線を強調する欄を選ぶ。null なら、見えている欄の線を控えめに出す。</summary>
        internal void SelectRow(string row)
        {
            _selectedRow = row;
            Repaint();
        }

        /// <summary>この行の位置を控える。</summary>
        private void RecordRow(string field, Rect row)
        {
            if (Event.current.type == EventType.Repaint)
            {
                _rows.Add((field, row));
            }
        }

        internal bool IsRowVisible(string row)
        {
            return row != null && _rows.Any(item => item.Row == row && IsVisible(item.Rect));
        }

        /// <summary>行の中央か、行の名前の上の、画面の中の座標（テストが、押す所とマウスを置く所に使う）。</summary>
        internal Vector2 PointOf(string row, bool onLabel = false)
        {
            Rect rect = _rows.First(item => item.Row == row).Rect;
            return (onLabel ? rect.position + new Vector2(30f, 8f) : rect.center) - scroll + _contentView.position;
        }

        /// <summary>フォーカスのある欄の行。なければ空。</summary>
        internal string FocusedRow => _focusedName;

        private bool IsVisible(Rect rect)
        {
            return rect.yMax > scroll.y && rect.yMin < scroll.y + _contentView.height;
        }

        /// <summary>キーボードで移った欄も、押した欄と同じく選ぶ。</summary>
        private void TrackFocus()
        {
            string name = (GUI.GetNameOfFocusedControl() ?? string.Empty).Split(AxisMark)[0];
            if (name == _focusedName)
            {
                return;
            }

            _focusedName = name;
            if (name.Length > 0)
            {
                _selectedRow = name;
            }
        }

        /// <summary>強調する欄。入力中 → 候補の比較 → マウスの下 → 選んだ欄の順。見えていない欄は飛ばす（選択は覚えたまま）。</summary>
        private string EmphasizedRow()
        {
            bool selected = IsRowVisible(_selectedRow);
            if (selected && EditorGUIUtility.editingTextField && _focusedName == _selectedRow)
            {
                return _selectedRow;
            }

            if (_checkField != null && _checked != null && IsRowVisible(_checkField))
            {
                return _checkField;
            }

            // 空間と対応しない欄の上を通るだけで、選んだ欄の線を消さない。
            if (IsRowVisible(_hoverRow) && (_shape.LinesFor(_hoverRow).Count > 0 || CandidatesOf(_hoverRow).Any()))
            {
                return _hoverRow;
            }

            return selected ? _selectedRow : null;
        }

        /// <summary>まだ設定に入れていない候補の部位を、行ごとに返す。</summary>
        private IEnumerable<YakimaTankShapeLine> CandidatesOf(string row)
        {
            IEnumerable<Transform> parts = row == _checkField ? new[] { _checked }
                : step != YakimaTankSetupStep.Model ? new Transform[0]
                : _rebind?.Items.Where(item => YakimaTankDiagnosticNavigation.RebindRow(item.Field) == row).Select(item => item.Target)
                  ?? _bulk?.Items.Where(item => BulkRow(item.Field) == row).SelectMany(item => item.State == YakimaTankBulkState.Choose ? ChoicesOf(item.Field) : item.Parts)
                  ?? new Transform[0];
            parts = parts.Concat(OffersOf(row));
            foreach (Transform part in parts.Where(part => part != null))
            {
                if (!_candidateLines.TryGetValue((row, part), out YakimaTankShapeLine line))
                {
                    line = _shape.Candidate(row, part);
                    _candidateLines.Add((row, part), line);
                }

                if (line != null)
                {
                    yield return line;
                }
            }
        }

        /// <summary>一括反映が 1 つに決められない欄の、選べる部位。割り当てか部位が変わるまで調べ直さない。</summary>
        private IEnumerable<Transform> ChoicesOf(string field)
        {
            if (!_choices.TryGetValue(field, out Transform[] parts))
            {
                parts = field == nameof(Settings.outputPrefabPath) ? new Transform[0] : _parts.Choices(field, settings).Select(info => info.Part).ToArray();
                _choices.Add(field, parts);
            }

            return parts;
        }

        /// <summary>ボタンの行に出している推奨か、まとめて入れる輪か、砲身にできる共通の親。</summary>
        private IEnumerable<Transform> OffersOf(string row)
        {
            return _recommended.SelectMany(item => item.Value.Options.Where((_, index) => OfferRow(item.Key, index) == row).Select(option => option.Info.Part))
                .Concat(_toAdd.Where(item => OfferRow(item.Key) == row).SelectMany(item => item.Value.Parts.Select(info => info.Part)))
                .Concat(_muzzleFixes.Where(fix => fix.Problem == null && OfferRow(fix.Field) == row).Select(fix => fix.Part));
        }

        private static string BulkRow(string field)
        {
            return "bulk:" + field;
        }

        /// <summary>まだ入れていない推奨（index 番目）と、まとめて入れる輪のボタンの行。</summary>
        internal static string OfferRow(string field, int index = 0)
        {
            return $"offer:{field}:{index}";
        }

        /// <summary>今の行の並びと選択から、Scene の線を決め直す。形は作り直さない。</summary>
        private void UpdateSceneLines()
        {
            if (_shape == null || _scene.Basis == YakimaTankSceneBasis.None)
            {
                SetSceneProblem(null);
                _scene.Show(new YakimaTankSceneLine[0]);
                return;
            }

            string emphasized = EmphasizedRow();
            string[] visible = _rows.Where(row => IsVisible(row.Rect)).Select(row => row.Row).Distinct().ToArray();
            List<YakimaTankSceneLine> lines = YakimaTankSetupSceneView.Choose(_shape, visible, emphasized);

            // 残す値を決めていない項目の線は、どちらの値で描いても、決まった値に見える。
            string[] conflicts = ShowsPlay ? _playRows.Where(row => row.Conflicts).Select(row => row.Name).ToArray() : new string[0];
            if (conflicts.Length > 0)
            {
                var hidden = new HashSet<YakimaTankShapeLine>(conflicts.SelectMany(_shape.LinesFor));
                lines.RemoveAll(line => hidden.Contains(line.Shape));
            }

            if (_appliedSeat != null && lines.Any(line => line.Shape.Kind == YakimaTankShapeKind.Seat))
            {
                lines = lines.Select(line => line.Shape.Kind == YakimaTankShapeKind.Seat ? new YakimaTankSceneLine(line.Shape, line.Strong, true) : line).ToList();
                lines.Add(new YakimaTankSceneLine(_appliedSeat, emphasized != null, false));
            }

            lines.AddRange((emphasized == null ? visible : new[] { emphasized })
                .SelectMany(CandidatesOf)
                .Select(line => new YakimaTankSceneLine(line, emphasized != null, true)));
            SetSceneProblem(emphasized == null ? null
                : conflicts.Contains(emphasized) ? $"{RowLabel(emphasized)}：残す値を選ぶと、線を描きます。"
                : _shape.ProblemOf(emphasized) is string problem ? $"{RowLabel(emphasized)}：{problem}"
                : lines.Any(line => !_scene.TryGetMatrix(line.Shape, out _)) ? $"{RowLabel(emphasized)}：車両の中に対応する部位が見つかりません。生成し直すと描きます。"
                : null);
            _scene.Show(lines);
        }

        /// <summary>行の名前。候補の行（bulk:・rebind:・offer:）は、欄の名前にする。</summary>
        private static string RowLabel(string row)
        {
            string[] names = row.Split(':');
            return YakimaTankFieldLabels.Label(names.Length == 1 ? row : names[1]);
        }

        private void SetSceneProblem(string problem)
        {
            if (_sceneProblem != problem)
            {
                _sceneProblem = problem;
                Repaint();
            }
        }
    }
}
