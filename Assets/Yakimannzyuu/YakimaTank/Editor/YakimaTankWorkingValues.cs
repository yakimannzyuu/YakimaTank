using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>Play で動かせる 1 項目の、設定の値・作業値・対象の車両へ最後に適用した値。中身が同じなら等しい。</summary>
    internal readonly struct YakimaTankPlayRow
    {
        internal YakimaTankPlayRow(string name, object before, object setting, object working, object applied)
        {
            Name = name;
            Before = before;
            Setting = setting;
            Working = working;
            Applied = applied;
        }

        internal string Name { get; }

        /// <summary>作業値を作ったときか、前に保存・追従したときの設定の値。</summary>
        internal object Before { get; }

        internal object Setting { get; }
        internal object Working { get; }

        /// <summary>適用した記録がなければ null。</summary>
        internal object Applied { get; }

        /// <summary>保存すると設定が変わる。</summary>
        internal bool Changed => !Working.Equals(Setting);

        /// <summary>試している間に設定も別の値へ変わり、どちらを残すか決められない。</summary>
        internal bool Conflicts => Changed && !Working.Equals(Before) && !Setting.Equals(Before);

        /// <summary>行に添える、車両との対応。言うことがなければ null。</summary>
        internal string Note => Applied == null ? Changed ? "車両への適用：未確認" : null
            : !Applied.Equals(Working) ? $"車両には未適用（反映中の値：{YakimaTankSettingsDefaults.Format(Applied)}）"
            : Changed ? "車両に適用済み（設定には未保存）"
            : null;
    }

    /// <summary>
    /// Play 中の作業値。作った元の設定と組にして持ち、元の設定が替わったら捨てて作り直す。
    /// 替わった後も前の複製を使い続けると、前の設定の値で、別の設定を上書きしてしまう。
    /// </summary>
    internal sealed class YakimaTankWorkingValues
    {
        private YakimaTankSetupSettingsV0_8 _source;
        private YakimaTankSetupSettingsV0_8 _values;
        private Dictionary<string, object> _before;
        private string _sourceJson;

        public YakimaTankSetupSettingsV0_8 For(YakimaTankSetupSettingsV0_8 source)
        {
            if (_values != null && _source == source)
            {
                return _values;
            }

            Discard();
            _values = Object.Instantiate(source);
            _values.hideFlags = HideFlags.DontSave;
            _source = source;
            _before = YakimaTankRuntimeValues.Read(source);
            _sourceJson = EditorJsonUtility.ToJson(source);
            return _values;
        }

        /// <summary>
        /// 触っていない（作ったときの値のままの）項目を、今の設定に合わせる。触った項目は残す。
        /// 合わせないと、検証と線が古い設定で行われ、触っていない項目まで「設定との差」に見える。
        /// 設定が変わっていなくても比べる。作ったときの値へ打ち直した項目を残すと、その古い値で、外から変わった設定を上書きする。
        /// except は、今は合わせない項目（なければ null）。
        /// </summary>
        internal void Follow(string except = null)
        {
            if (_values == null || _source == null)
            {
                return;
            }

            Dictionary<string, object> setting = YakimaTankRuntimeValues.Read(_source);
            Dictionary<string, object> working = YakimaTankRuntimeValues.Read(_values);
            foreach (string name in setting.Keys)
            {
                if (name != except && (working[name].Equals(_before[name]) || working[name].Equals(setting[name])))
                {
                    working[name] = setting[name];
                    _before[name] = setting[name];
                }
            }

            string json = EditorJsonUtility.ToJson(_source);
            if (json != _sourceJson)
            {
                // 部位や出力先など、Play で動かさない項目も今の設定に合わせる。
                _sourceJson = json;
                EditorUtility.CopySerialized(_source, _values);
                _values.hideFlags = HideFlags.DontSave;
            }

            foreach (KeyValuePair<string, object> pair in working)
            {
                Write(pair.Key, pair.Value);
            }
        }

        /// <summary>項目ごとの比較。applied は対象の車両へ最後に適用した値（なければ null）。</summary>
        internal YakimaTankPlayRow[] Rows(IReadOnlyDictionary<string, object> applied)
        {
            Dictionary<string, object> setting = YakimaTankRuntimeValues.Read(_source);
            Dictionary<string, object> working = YakimaTankRuntimeValues.Read(_values);
            return YakimaTankRuntimeValues.AllNames
                .Select(name => new YakimaTankPlayRow(name, _before[name], setting[name], working[name], applied?[name]))
                .ToArray();
        }

        /// <summary>ぶつかった項目で、どちらを残すかを決める。設定には書かない。</summary>
        internal void Resolve(string name, bool keepWorking)
        {
            object setting = YakimaTankRuntimeValues.SettingsField(name).GetValue(_source);
            _before[name] = setting;
            if (!keepWorking)
            {
                Write(name, setting);
            }
        }

        public void Discard()
        {
            if (_values != null)
            {
                Object.DestroyImmediate(_values);
            }

            _values = null;
            _source = null;
            _before = null;
            _sourceJson = null;
        }

        private void Write(string name, object value)
        {
            YakimaTankRuntimeValues.SettingsField(name).SetValue(_values, value);
        }
    }
}
