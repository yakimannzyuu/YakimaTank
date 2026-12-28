using System;
using System.Collections.Generic;
using System.Linq;
using UdonSharpEditor;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Udon;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>対象に選べる車両 1 台。</summary>
    internal sealed class YakimaTankPlayTarget
    {
        internal UdonBehaviour Vehicle;

        /// <summary>シーンと完全な階層パス（同じ名前の中の順を含む）。Play の前後で同じ車両を見つけるのに使う。</summary>
        internal string Key;

        /// <summary>画面に出す名前。</summary>
        internal string Label;
    }

    /// <summary>
    /// Scene の線と Play 中の調整が共有する、対象の車両の選択。今の設定の生成 Prefab から置いた車両（出し直した物を含む）だけを選べる。
    /// 選んだ車両が消えたら未選択にする。ほかの車両へ自動で移すと、気づかないまま別の車両に値を書くため。
    /// </summary>
    [Serializable]
    internal sealed class YakimaTankPlayTargets
    {
        // Play の間に選び直しても、抜けたら編集中の選択に戻す。実行中に出し直した車両は、Play を抜けると消えるため。
        [SerializeField] private string editKey = string.Empty;
        // 未選択にしたことも控える。パスだけを控えると、消えた車両の番号を継いだ別の車両を、Play の開始や再読込で選び直す。
        [SerializeField] private bool editUnselected;

        // Play 中の選択。Play 中の再読込（スクリプトの変更）で編集中の選択に戻ると、別の車両に値を書いてしまうので、これも残す。
        [SerializeField] private string playKey = string.Empty;
        [SerializeField] private bool playDecided;
        [SerializeField] private bool playUnselected;
        [NonSerialized] private UdonBehaviour _vehicle;
        [NonSerialized] private bool _stale = true;
        [NonSerialized] private object _input;
        [NonSerialized] private Settings _settings;
        [NonSerialized] private YakimaTankPlayTarget[] _all = new YakimaTankPlayTarget[0];
        [NonSerialized] private UdonBehaviour[] _sceneVehicles = new UdonBehaviour[0];

        /// <summary>選べる車両。シーンの順、その中は階層の順。</summary>
        internal IReadOnlyList<YakimaTankPlayTarget> All => _all ?? (_all = new YakimaTankPlayTarget[0]);

        /// <summary>開いているシーンの、対象に選べない物も含めたすべての車両（仮表示を重ねないため）。</summary>
        internal IEnumerable<UdonBehaviour> SceneVehicles => (_sceneVehicles ?? new UdonBehaviour[0]).Where(vehicle => vehicle != null);

        /// <summary>選んでいる車両。未選択・消えた・今の設定の車両でなくなったときは null。</summary>
        internal YakimaTankPlayTarget Current => _vehicle == null ? null : All.FirstOrDefault(target => target.Vehicle == _vehicle);

        /// <summary>調べた後に消えた車両があるか。</summary>
        internal bool HasMissing => All.Any(target => target.Vehicle == null);

        /// <summary>シーンを調べた回数（描き直しだけでは調べ直さないことを、テストで確かめる）。</summary>
        internal int Scans { get; private set; }

        /// <summary>未選択の理由。選んでいれば null。</summary>
        internal string Problem => Current != null ? null
            : All.Count == 0 ? "この設定の生成 Prefab から置いた車両が、開いているシーンにありません。"
            : _vehicle != null ? "選んでいた車両は、今の設定の生成 Prefab の車両ではありません。対象の車両を選び直してください。"
            : "対象の車両が未選択です（選んでいた車両が見つからないときも、ほかの車両へ自動では移しません）。選んでください。";

        private string Key
        {
            get => EditorApplication.isPlaying && !string.IsNullOrEmpty(playKey) ? playKey : editKey;
            set
            {
                if (EditorApplication.isPlaying)
                {
                    playKey = value;
                }
                else
                {
                    editKey = value;
                }
            }
        }

        private bool Unselected
        {
            get => EditorApplication.isPlaying && playDecided ? playUnselected : editUnselected;
            set
            {
                if (EditorApplication.isPlaying)
                {
                    playDecided = true;
                    playUnselected = value;
                }
                else
                {
                    editUnselected = value;
                }
            }
        }

        /// <summary>Play の開始や再読込でオブジェクトが作り直される前に、選んでいる車両の今のパスを控える（名前・並び・シーンの保存先は、調べた後にも変わる）。</summary>
        internal void Remember()
        {
            if (ReferenceEquals(_vehicle, null))
            {
                return;
            }

            if (_vehicle == null)
            {
                Unselected = true;
            }
            else
            {
                Key = KeyOf(_vehicle);
            }
        }

        /// <summary>次の <see cref="Refresh"/> でシーンを調べ直す。</summary>
        internal void MarkStale()
        {
            _stale = true;
        }

        /// <summary>Play の開始と終了でオブジェクトが作り直された後に、控えたパスから同じ車両を選び直す。</summary>
        internal void Reconnect()
        {
            playKey = string.Empty;
            playDecided = false;
            _vehicle = null;
            _stale = true;
        }

        /// <summary>選択を忘れ、次に調べるときに既定の車両（この設定で配置した車両、なければ最初の車両）を選ぶ。</summary>
        internal void Forget()
        {
            Reconnect();
            editKey = string.Empty;
            editUnselected = false;
        }

        /// <summary>利用者が選んだ車両か、出し直しで置き換わった車両を選ぶ。null なら未選択にする。</summary>
        internal void Select(UdonBehaviour vehicle)
        {
            _vehicle = vehicle;
            Unselected = vehicle == null;
            _stale = true;
            if (vehicle != null)
            {
                Key = KeyOf(vehicle);
            }
        }

        /// <summary>シーン・設定・生成物が変わっていれば、車両を調べ直す。outputVersion は生成の記録を書いた回数。</summary>
        internal void Refresh(Settings settings, int outputVersion)
        {
            // 切り替わる途中のシーンを調べると、作り直される前の車両を「消えた」と取り違える。
            if (EditorApplication.isPlaying != EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            if (!ReferenceEquals(_settings, null) && _settings != settings)
            {
                Forget();
            }

            _settings = settings;
            object input = (settings.outputPrefabPath, settings.placementId, outputVersion);
            if (!_stale && input.Equals(_input) && !HasMissing)
            {
                return;
            }

            _stale = false;
            _input = input;
            Scans++;
            Find(settings);
            if (!ReferenceEquals(_vehicle, null))
            {
                if (_vehicle == null)
                {
                    _vehicle = null;
                    Unselected = true;
                }
                else if (Current != null)
                {
                    Key = Current.Key;
                }

                return;
            }

            if (Unselected)
            {
                return;
            }

            YakimaTankPlayTarget found = string.IsNullOrEmpty(Key) ? Default(settings) : _all.FirstOrDefault(target => target.Key == Key);
            if (found != null)
            {
                Select(found.Vehicle);
                _stale = false;
            }
            else if (!string.IsNullOrEmpty(Key))
            {
                Unselected = true;
            }
        }

        private YakimaTankPlayTarget Default(Settings settings)
        {
            string container = YakimaTankScenePlacement.ContainerName(settings.placementId);
            return _all.FirstOrDefault(target => target.Vehicle.transform.parent != null && target.Vehicle.transform.parent.name == container) ?? _all.FirstOrDefault();
        }

        private void Find(Settings settings)
        {
            Scene[] scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(scene => scene.isLoaded).ToArray();
            _sceneVehicles = scenes
                .SelectMany(scene => scene.GetRootGameObjects())
                .SelectMany(root => root.GetComponentsInChildren<UdonBehaviour>())
                .Where(behaviour => UdonSharpEditorUtility.GetUdonSharpBehaviourType(behaviour) == typeof(YakimaTankVehicle))
                .ToArray();
            _all = _sceneVehicles
                .Where(vehicle => YakimaTankPlayTuning.TargetProblem(vehicle, settings) == null)
                .Select(vehicle => new YakimaTankPlayTarget { Vehicle = vehicle, Key = KeyOf(vehicle), Label = LabelOf(vehicle, scenes) })
                .ToArray();
        }

        private static string KeyOf(UdonBehaviour vehicle)
        {
            return vehicle.gameObject.scene.path + "|" + YakimaTankModelPaths.GetScenePath(vehicle.transform);
        }

        private static string LabelOf(UdonBehaviour vehicle, Scene[] scenes)
        {
            Scene scene = vehicle.gameObject.scene;
            string name = string.IsNullOrEmpty(scene.name) ? "無題" : scene.name;
            Scene[] same = scenes.Where(item => item.name == scene.name).ToArray();
            string number = same.Length > 1 ? $"[{Array.IndexOf(same, scene)}]" : string.Empty;

            // ポップアップは「/」を入れ子のメニューにするので、別の区切りにする。
            return $"{name}{number} › {YakimaTankModelPaths.GetScenePath(vehicle.transform).Replace("/", " › ")}";
        }
    }
}
