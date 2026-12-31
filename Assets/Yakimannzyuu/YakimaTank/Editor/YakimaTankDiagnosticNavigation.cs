using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 診断が指す欄 1 つ（項目・左右・配列の位置・モデルの中のパス）。画面が日本語の文を読み解かずに移れるようにする。
    /// 配列の要素は検証したときの並びも控える。並びが変わった後に、同じ番号の別の要素へ移らないため。
    /// </summary>
    internal sealed class YakimaTankDiagnosticPlace
    {
        private static readonly Regex Element = new Regex(@"^(\w+)\[(\d+)\](.*)$", RegexOptions.CultureInvariant);

        private string _list;
        private string _member;
        private int[] _ids;

        private YakimaTankDiagnosticPlace(string field)
        {
            Field = field;
            Side = field.StartsWith("left") ? YakimaTankPartSide.Left
                : field.StartsWith("right") ? YakimaTankPartSide.Right
                : (YakimaTankPartSide?)null;
        }

        /// <summary>検証したときの、画面の識別子（例：mass・leftWheels[1]・armorZones[0].part）。</summary>
        internal string Field { get; }

        /// <summary>左右の別がある欄なら、その側。</summary>
        internal YakimaTankPartSide? Side { get; }

        /// <summary>配列の要素の番号（0 から）。要素でなければ -1。</summary>
        internal int Index { get; private set; } = -1;

        /// <summary>指している部位の、属するモデルの中のパス。空の欄・見つからない部位は null。</summary>
        internal string Path { get; private set; }

        /// <summary>単独の欄か、配列の見出し。</summary>
        internal static YakimaTankDiagnosticPlace Of(string field)
        {
            return new YakimaTankDiagnosticPlace(field ?? string.Empty);
        }

        /// <summary>部位を指す欄。配列の要素なら、今の並びも控える。</summary>
        internal static YakimaTankDiagnosticPlace At(Settings settings, string field)
        {
            var place = new YakimaTankDiagnosticPlace(field);
            var serialized = new SerializedObject(settings);
            var part = YakimaTankPartFields.Find(serialized, field)?.objectReferenceValue as Component;
            place.Path = part == null ? null : YakimaTankModelPaths.GetPath(part.transform, part.transform.root);
            Match element = Element.Match(field);
            if (element.Success)
            {
                place._list = element.Groups[1].Value;
                place._member = element.Groups[3].Value;
                place.Index = int.Parse(element.Groups[2].Value);
                place._ids = place.CurrentIds(serialized);
            }

            return place;
        }

        /// <summary>
        /// 今の設定での識別子。並びが変わっていれば同じ部位の新しい番号、1 つに決まらなければ配列の見出し。
        /// </summary>
        internal string Locate(Settings settings)
        {
            if (Index < 0)
            {
                return Field;
            }

            int[] now = CurrentIds(new SerializedObject(settings));
            if (now.SequenceEqual(_ids))
            {
                return Field;
            }

            int id = _ids[Index];
            return id != 0 && now.Count(other => other == id) == 1
                ? $"{_list}[{System.Array.IndexOf(now, id)}]{_member}"
                : _list;
        }

        private int[] CurrentIds(SerializedObject serialized)
        {
            int size = serialized.FindProperty(_list).arraySize;
            return Enumerable.Range(0, size)
                .Select(index => YakimaTankPartFields.Find(serialized, $"{_list}[{index}]{_member}").objectReferenceInstanceIDValue).ToArray();
        }
    }

    /// <summary>診断 1 つと、それを数える手順・下に出す行。</summary>
    internal sealed class YakimaTankDiagnosticEntry
    {
        internal YakimaTankDiagnosticEntry(Settings settings, SetupDiagnostic diagnostic)
        {
            Diagnostic = diagnostic;
            Places = diagnostic.Places.Count > 0 ? diagnostic.Places : new[] { YakimaTankDiagnosticPlace.Of(diagnostic.Field) };
            YakimaTankDiagnosticTarget[] targets = Places.Select(place => YakimaTankDiagnosticNavigation.Resolve(settings, diagnostic, place)).ToArray();
            Step = targets[0].Step;

            // 手順をまたぐ診断は、最初の欄の手順だけに数え、行の下にもそこだけに出す。印が ✓ の手順に Error が見えるのを防ぐ。
            Rows = targets.Where(target => target.Step == Step).Select(target => target.Row).Distinct().ToArray();
            NeedsInspector = targets[0].NeedsInspector;
        }

        internal SetupDiagnostic Diagnostic { get; }
        internal IReadOnlyList<YakimaTankDiagnosticPlace> Places { get; }
        internal YakimaTankSetupStep Step { get; }
        internal IReadOnlyList<string> Rows { get; }

        /// <summary>この画面に編集欄がなく、設定アセットの Inspector で直す。</summary>
        internal bool NeedsInspector { get; }

        internal bool IsError => Diagnostic.Severity == SetupSeverity.Error;
    }

    /// <summary>移る手順と行。</summary>
    internal readonly struct YakimaTankDiagnosticTarget
    {
        internal YakimaTankDiagnosticTarget(YakimaTankSetupStep step, string row, bool needsInspector = false)
        {
            Step = step;
            Row = row;
            NeedsInspector = needsInspector;
        }

        internal YakimaTankSetupStep Step { get; }
        internal string Row { get; }
        internal bool NeedsInspector { get; }
    }

    /// <summary>検証の診断を、画面の手順と行へ結び付ける。検証の式は持たず、共通の検証の結果だけを使う。</summary>
    internal static class YakimaTankDiagnosticNavigation
    {
        /// <summary>
        /// 画面に出す診断。欄のない全体の診断・Error・Warning の順で、同じ重さの中は手順の順。
        /// 履帯のクリップの Warning は、生成と同じ解決（YakimaTankTrackDisplay）の結果を足す。
        /// </summary>
        internal static IReadOnlyList<YakimaTankDiagnosticEntry> Collect(Settings settings)
        {
            return YakimaTankSetupValidator.Validate(settings)
                .Concat(YakimaTankTrackDisplay.Diagnose(settings))
                .Select(diagnostic => new YakimaTankDiagnosticEntry(settings, diagnostic))
                .OrderBy(entry => string.IsNullOrEmpty(entry.Diagnostic.Field) ? 0 : 1)
                .ThenBy(entry => entry.IsError ? 0 : 1)
                .ThenBy(entry => entry.Step)
                .ToArray();
        }

        /// <summary>今の設定での移り先。診断を作った後に配列が変わっていても、別の要素は選ばない。</summary>
        internal static YakimaTankDiagnosticTarget Resolve(Settings settings, SetupDiagnostic diagnostic, YakimaTankDiagnosticPlace place)
        {
            string field = place.Locate(settings);
            string listRow = ListRow(diagnostic);
            if (field.Length == 0)
            {
                return new YakimaTankDiagnosticTarget(YakimaTankSetupStep.Output, listRow);
            }

            // 砲塔が 2 組以上なら、残す組を人が Inspector で決める。固定 1 組の欄では直せない。
            bool manyTurrets = field == nameof(Settings.turrets) && (settings.turrets?.Length ?? 0) > 1;
            if (!manyTurrets && YakimaTankFieldLabels.TryLocate(new SerializedObject(settings), field, out YakimaTankSetupStep step, out _))
            {
                // 半径の欄は手順 1 にもある。半径を求められない転輪を選んだその場で直せるよう、診断は手順 1 に数える。
                // 手順 1 の欄は元のモデルを選ぶまで出ないので、その間は手順 2 のまま。
                if (field == nameof(Settings.wheelRadius) && settings.modelPrefab != null)
                {
                    step = YakimaTankSetupStep.Model;
                }

                return new YakimaTankDiagnosticTarget(step, field == nameof(Settings.turrets) ? YakimaTankSetupValidator.TurretField : field);
            }

            // 編集欄のない装甲と 2 組目以降の砲塔も、旧参照だけは「差し替えで確認する項目」で結び直せる。
            return diagnostic.Reason == SetupDiagnosticReason.OldReference && YakimaTankPartFields.CurrentId(settings, field) != 0
                ? new YakimaTankDiagnosticTarget(YakimaTankSetupStep.Model, RebindRow(field))
                : new YakimaTankDiagnosticTarget(YakimaTankSetupStep.Output, listRow, true);
        }

        /// <summary>手順 8 の一覧の行。</summary>
        internal static string ListRow(SetupDiagnostic diagnostic)
        {
            return "list:" + diagnostic.Field;
        }

        /// <summary>「差し替えで確認する項目」の行。</summary>
        internal static string RebindRow(string field)
        {
            return "rebind:" + field;
        }

        /// <summary>手順の印。Error があればその数、なければ Warning の数。どちらもなければ、調整の手順は既定との差、ほかは ✓。</summary>
        internal static string Mark(IEnumerable<YakimaTankDiagnosticEntry> entries, YakimaTankSetupStep step, int? changed)
        {
            string count = CountText(entries.Where(entry => entry.Step == step), false);
            return count != null ? $"（{count}）"
                : changed == null ? " ✓"
                : changed == 0 ? "（既定）"
                : $"（変更 {changed}）";
        }

        /// <summary>「Error n」か「Warning n」。both なら両方を並べる。診断がなければ null。</summary>
        internal static string CountText(IEnumerable<YakimaTankDiagnosticEntry> entries, bool both)
        {
            YakimaTankDiagnosticEntry[] all = entries.ToArray();
            int errors = all.Count(entry => entry.IsError);
            int warnings = all.Length - errors;
            return errors > 0 && warnings > 0 && both ? $"Error {errors}・Warning {warnings}"
                : errors > 0 ? $"Error {errors}"
                : warnings > 0 ? $"Warning {warnings}"
                : null;
        }

        /// <summary>この画面で編集できない項目の、今の値。</summary>
        internal static string CurrentValue(Settings settings, string field)
        {
            switch (field)
            {
                case nameof(Settings.driveType): return settings.driveType.ToString();
                case nameof(Settings.seatRoles): return settings.seatRoles == 0 ? "なし" : settings.seatRoles.ToString();
                case nameof(Settings.turrets): return $"{settings.turrets?.Length ?? 0} 組";
                case nameof(Settings.armorZones): return $"{settings.armorZones?.Length ?? 0} 個";
                default: return null;
            }
        }
    }
}
