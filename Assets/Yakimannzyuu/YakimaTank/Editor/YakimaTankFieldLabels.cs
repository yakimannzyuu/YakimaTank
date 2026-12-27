using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>セットアップ画面の手順。値は画面に出す番号。</summary>
    internal enum YakimaTankSetupStep
    {
        Model = 1,
        Drive = 2,
        Crew = 3,
        Weapon = 4,
        Life = 5,
        Effects = 6,
        Sync = 7,
        Output = 8
    }

    /// <summary>設定の 1 項目の、画面での名前・単位・置き場。</summary>
    internal sealed class YakimaTankFieldInfo
    {
        public string Name;
        public string Label;
        public string Unit;

        /// <summary>置く手順。画面に編集欄を出さない項目は null。</summary>
        public YakimaTankSetupStep? Step;

        /// <summary>手順の中の小見出し。</summary>
        public string Section;
    }

    /// <summary>
    /// 設定の項目の名前・単位・置く手順の、ただ 1 つの表（セットアップ画面 SPEC の 1.3）。手順 2 以降の行はこの表の順に並べる。
    /// 表にない項目は、どちらの表示でも変数名を出す。
    /// </summary>
    internal static class YakimaTankFieldLabels
    {
        internal const string TrackSection = "履帯";
        private const string NativePreference = "Yakimannzyuu.YakimaTank.Setup.NativeFieldNames";

        private static readonly Regex Element = new Regex(@"^(\w+)\[(\d{1,6})\](?:\.(\w+))?$", RegexOptions.CultureInvariant);

        internal static readonly IReadOnlyList<YakimaTankFieldInfo> Fields = CreateFields();

        private static readonly Dictionary<string, YakimaTankFieldInfo> ByName = Fields.ToDictionary(field => field.Name);

        /// <summary>配列の要素の中の項目名。</summary>
        private static readonly Dictionary<string, Dictionary<string, string>> Members = new Dictionary<string, Dictionary<string, string>>
        {
            [nameof(Settings.turrets)] = new Dictionary<string, string>
            {
                [nameof(YakimaTankTurretEntry.turret)] = "砲塔",
                [nameof(YakimaTankTurretEntry.barrel)] = "砲身",
                [nameof(YakimaTankTurretEntry.muzzle)] = "砲口"
            },
            [nameof(Settings.armorZones)] = new Dictionary<string, string>
            {
                [nameof(YakimaTankArmorZone.part)] = "部位",
                [nameof(YakimaTankArmorZone.face)] = "面",
                [nameof(YakimaTankArmorZone.value)] = "値"
            }
        };

        /// <summary>項目の名前を変数名で出すか。人ごとの好みなので EditorPrefs に覚え、設定アセットには入れない。</summary>
        internal static bool Native
        {
            get => EditorPrefs.GetBool(NativePreference, false);
            set => EditorPrefs.SetBool(NativePreference, value);
        }

        internal static string StepTitle(YakimaTankSetupStep step)
        {
            switch (step)
            {
                case YakimaTankSetupStep.Model: return "モデルと部位";
                case YakimaTankSetupStep.Drive: return "走行・足回り";
                case YakimaTankSetupStep.Crew: return "乗降・操作";
                case YakimaTankSetupStep.Weapon: return "砲塔・武器";
                case YakimaTankSetupStep.Life: return "HP・復活";
                case YakimaTankSetupStep.Effects: return "音・見た目";
                case YakimaTankSetupStep.Sync: return "同期・接触";
                default: return "生成と配置";
            }
        }

        internal static IEnumerable<YakimaTankFieldInfo> In(YakimaTankSetupStep step)
        {
            return Fields.Where(field => field.Step == step);
        }

        /// <summary>置く手順。配列の要素（例：turrets[0].barrel）は、その配列の手順。表にない項目と、編集欄を出さない項目は null。</summary>
        internal static YakimaTankSetupStep? StepOf(string name)
        {
            Match element = Element.Match(name ?? string.Empty);
            string key = element.Success ? element.Groups[1].Value : name ?? string.Empty;
            return ByName.TryGetValue(key, out YakimaTankFieldInfo info) ? info.Step : null;
        }

        /// <summary>
        /// 識別子（例：mass・leftWheels[1]・turrets[0].barrel）の行がある手順。行がなければ理由を返す。
        /// 砲塔は固定 1 組の行がいつもあるので、要素 0 は空の設定でも見つかる。
        /// </summary>
        internal static bool TryLocate(SerializedObject serialized, string name, out YakimaTankSetupStep step, out string error)
        {
            step = default;
            Match element = Element.Match(name ?? string.Empty);
            string key = element.Success ? element.Groups[1].Value : name ?? string.Empty;
            if (!ByName.TryGetValue(key, out YakimaTankFieldInfo info))
            {
                error = $"「{name}」という項目はありません。変数名（例：mass・leftWheels[1]・turrets[0].barrel）で指定してください。";
                return false;
            }

            if (info.Step == null)
            {
                error = $"「{name}」は、この画面に編集欄がありません。設定アセットの Inspector で確かめてください。";
                return false;
            }

            step = info.Step.Value;
            error = null;
            if (!element.Success)
            {
                return true;
            }

            SerializedProperty list = serialized.FindProperty(key);
            string member = element.Groups[3].Value;
            bool isTurret = key == nameof(Settings.turrets);
            if (!list.isArray || list.propertyType == SerializedPropertyType.String ||
                (isTurret ? !Members[key].ContainsKey(member) : member.Length > 0))
            {
                error = $"「{name}」という項目はありません。";
                return false;
            }

            int index = int.Parse(element.Groups[2].Value);
            if (isTurret && index == 0)
            {
                return true;
            }

            if (index >= list.arraySize)
            {
                error = $"「{name}」は範囲外です（{key} は {list.arraySize} 個。番号は 0 から）。";
                return false;
            }

            if (isTurret)
            {
                error = $"「{name}」は、この画面では編集できません（編集するのは 1 組目だけ）。設定アセットの Inspector で確かめてください。";
                return false;
            }

            return true;
        }

        internal static string Label(string name)
        {
            return Label(name, Native);
        }

        internal static string Label(string name, bool native)
        {
            if (native || string.IsNullOrEmpty(name))
            {
                return name;
            }

            if (ByName.TryGetValue(name, out YakimaTankFieldInfo info))
            {
                return string.IsNullOrEmpty(info.Unit) ? info.Label : $"{info.Label}（{info.Unit}）";
            }

            Match element = Element.Match(name);
            if (!element.Success || !ByName.TryGetValue(element.Groups[1].Value, out YakimaTankFieldInfo array))
            {
                return name;
            }

            // 日本語の番号は 1 から、変数名の添字は 0 から。
            string label = $"{array.Label} {int.Parse(element.Groups[2].Value) + 1}";
            if (!element.Groups[3].Success)
            {
                return label;
            }

            return Members.TryGetValue(array.Name, out Dictionary<string, string> members) &&
                members.TryGetValue(element.Groups[3].Value, out string member)
                ? $"{label}・{member}"
                : name;
        }

        /// <summary>行の名前と説明。説明には、もう一方の表示の名前も入れて、どちらの表示からも対応が分かるようにする。</summary>
        internal static GUIContent Content(string name, string description = null)
        {
            bool native = Native;
            string japanese = Label(name, false);
            string tooltip = native
                ? string.IsNullOrEmpty(description) ? japanese : $"{japanese}\n{description}"
                : string.IsNullOrEmpty(description) ? name : $"{description}\n{name}";
            return new GUIContent(native ? name : japanese, tooltip);
        }

        private static List<YakimaTankFieldInfo> CreateFields()
        {
            var fields = new List<YakimaTankFieldInfo>();
            void Add(YakimaTankSetupStep? step, string section, string name, string label, string unit = null)
            {
                fields.Add(new YakimaTankFieldInfo { Name = name, Label = label, Unit = unit, Step = step, Section = section });
            }

            YakimaTankSetupStep step = YakimaTankSetupStep.Model;
            Add(step, "モデル", nameof(Settings.modelPrefab), "元のモデル");
            Add(step, "モデル", nameof(Settings.modelRotation), "向きの補正", "度");
            Add(step, "必須の部位", nameof(Settings.body), "車体");
            Add(step, "必須の部位", nameof(Settings.turrets), "砲塔");
            Add(step, "必須の部位", nameof(Settings.leftWheels), "左の転輪");
            Add(step, "必須の部位", nameof(Settings.rightWheels), "右の転輪");
            Add(step, "見た目の部位（任意）", nameof(Settings.leftExtraWheels), "回すだけの左の輪");
            Add(step, "見た目の部位（任意）", nameof(Settings.rightExtraWheels), "回すだけの右の輪");
            Add(step, "見た目の部位（任意）", nameof(Settings.leftTrackTarget), "左の履帯の対象");
            Add(step, "見た目の部位（任意）", nameof(Settings.rightTrackTarget), "右の履帯の対象");

            step = YakimaTankSetupStep.Drive;
            Add(step, "走行", nameof(Settings.mass), "質量", "kg");
            Add(step, "走行", nameof(Settings.driveTorque), "駆動トルク", "N·m");
            Add(step, "走行", nameof(Settings.brakeTorque), "ブレーキトルク", "N·m");
            Add(step, "走行", nameof(Settings.idleBrakeTorque), "無入力時のブレーキトルク", "N·m");
            Add(step, "走行", nameof(Settings.maxForwardSpeed), "前進の最高速度", "m/s");
            Add(step, "走行", nameof(Settings.maxReverseSpeed), "後退の最高速度", "m/s");
            Add(step, "走行", nameof(Settings.maxTurnRate), "旋回の最大の速さ", "度/秒");
            Add(step, "走行", nameof(Settings.turnAcceleration), "旋回の加速", "度/秒²");
            Add(step, "走行", nameof(Settings.centerOfMassOffset), "重心のずらし", "m");
            Add(step, "足回り", nameof(Settings.wheelRadius), "転輪の半径", "m。0 で自動");
            Add(step, "足回り", nameof(Settings.wheelMass), "転輪の質量", "kg");
            Add(step, "足回り", nameof(Settings.suspensionDistance), "サスペンションの長さ", "m");
            Add(step, "足回り", nameof(Settings.suspensionSpring), "サスペンションのばね", "N/m。0 で自動");
            Add(step, "足回り", nameof(Settings.suspensionDamper), "サスペンションの減衰", "N·s/m。0 で自動");
            Add(step, "足回り", nameof(Settings.forwardFrictionStiffness), "前後の摩擦の強さ", "倍");
            Add(step, "足回り", nameof(Settings.sidewaysFrictionStiffness), "左右の摩擦の強さ", "倍");

            step = YakimaTankSetupStep.Crew;
            Add(step, "座席", nameof(Settings.seatOffset), "座席のずらし", "m");
            Add(step, "VR の操作", nameof(Settings.gripThreshold), "握ったとみなす値", "0〜1");
            Add(step, "VR の操作", nameof(Settings.maxTwistAngle), "ねじりの最大角", "度");
            Add(step, "VR の操作", nameof(Settings.maxPushDistance), "前後の最大距離", "m");
            Add(step, "VR の操作", nameof(Settings.reverseThreshold), "後退に入る入力", "0〜1");
            Add(step, "VR の操作", nameof(Settings.deadzone), "不感帯", "0〜1");

            step = YakimaTankSetupStep.Weapon;
            Add(step, "砲塔・武器", nameof(Settings.turretTurnRate), "砲塔の回る速さ", "度/秒");
            Add(step, "砲塔・武器", nameof(Settings.gunTurnRate), "砲身の回る速さ", "度/秒");
            Add(step, "砲塔・武器", nameof(Settings.gunPitchMin), "砲身の下限の角度", "度");
            Add(step, "砲塔・武器", nameof(Settings.gunPitchMax), "砲身の上限の角度", "度");
            Add(step, "砲塔・武器", nameof(Settings.shellSpeed), "弾速", "m/s");
            Add(step, "砲塔・武器", nameof(Settings.shellGravity), "砲弾に掛かる重力", "m/s²");
            Add(step, "砲塔・武器", nameof(Settings.shellLifetime), "砲弾の寿命", "秒");
            Add(step, "砲塔・武器", nameof(Settings.reloadTime), "装填の時間", "秒");

            step = YakimaTankSetupStep.Life;
            Add(step, "HP・復活", nameof(Settings.maxHealth), "最大 HP");
            Add(step, "HP・復活", nameof(Settings.damage), "1 発のダメージ");
            Add(step, "HP・復活", nameof(Settings.respawnDelay), "復活までの時間", "秒");

            step = YakimaTankSetupStep.Effects;
            Add(step, "輪", nameof(Settings.animateRoadWheels), "輪を回す");
            Add(step, "輪", nameof(Settings.leftWheelAxis), "左の輪の軸");
            Add(step, "輪", nameof(Settings.rightWheelAxis), "右の輪の軸");
            Add(step, "輪", nameof(Settings.invertLeftWheels), "左の輪の向きを逆にする");
            Add(step, "輪", nameof(Settings.invertRightWheels), "右の輪の向きを逆にする");
            Add(step, TrackSection, nameof(Settings.leftTrackClip), "左の履帯のクリップ");
            Add(step, TrackSection, nameof(Settings.leftTrackCycleMeters), "左の履帯の周期", "m");
            Add(step, TrackSection, nameof(Settings.rightTrackClip), "右の履帯のクリップ");
            Add(step, TrackSection, nameof(Settings.rightTrackCycleMeters), "右の履帯の周期", "m");
            Add(step, "エンジン音", nameof(Settings.engineLoopClip), "エンジン音のループ");
            Add(step, "エンジン音", nameof(Settings.engineFullLoadSpeed), "負荷が最大になる速さ", "m/s");
            Add(step, "エンジン音", nameof(Settings.engineIdlePitch), "アイドルの高さ", "倍");
            Add(step, "エンジン音", nameof(Settings.engineFullPitch), "最大負荷の高さ", "倍");
            Add(step, "エンジン音", nameof(Settings.engineIdleVolume), "アイドルの音量", "0〜1");
            Add(step, "エンジン音", nameof(Settings.engineFullVolume), "最大負荷の音量", "0〜1");
            Add(step, "エンジン音", nameof(Settings.engineResponseSeconds), "負荷の変わり方の時定数", "秒");
            Add(step, "発射", nameof(Settings.fireClip), "発射音");
            Add(step, "発射", nameof(Settings.muzzleFlashPrefab), "砲口の閃光の Prefab");
            Add(step, "着弾", nameof(Settings.impactEffectPrefab), "着弾の表示の Prefab");
            Add(step, "破壊", nameof(Settings.destroyedEffectPrefab), "破壊されている間の Prefab");
            Add(step, "破壊", nameof(Settings.destroyedBurstPrefab), "破壊の瞬間の Prefab");

            step = YakimaTankSetupStep.Sync;
            Add(step, "同期", nameof(Settings.sendInterval), "送る間隔", "秒");
            Add(step, "同期", nameof(Settings.maxExtrapolation), "先へ進めて見せる上限", "秒");
            Add(step, "接触", nameof(Settings.contactStopRate), "寄る速さを消す速さ", "1/秒");
            Add(step, "接触", nameof(Settings.contactPushStrength), "押し返す強さ", "1/秒²");
            Add(step, "接触", nameof(Settings.contactMaxPushAcceleration), "押し返す加速の上限", "m/s²");

            Add(YakimaTankSetupStep.Output, "出力", nameof(Settings.outputPrefabPath), "出力先の Prefab");

            // 今の版の画面には編集欄を出さないが、診断の頭に名前が出る項目。
            Add(null, null, nameof(Settings.schemaVersion), "設定の版");
            Add(null, null, nameof(Settings.driveType), "駆動方式");
            Add(null, null, nameof(Settings.seatRoles), "座席の乗員ロール");
            Add(null, null, nameof(Settings.armorZones), "装甲");
            return fields;
        }
    }
}
