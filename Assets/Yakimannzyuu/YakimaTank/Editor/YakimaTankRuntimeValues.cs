using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UdonSharp;
using UdonSharpEditor;
using UnityEngine;
using VRC.Udon;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// Play 中に再適用できる値。設定アセットと、値を受ける Udon（車両・座席・VR の入力・同期・武器・生存の状態・走行の演出）で同じ名前のフィールドにし、
    /// 生成でも Play 中の再適用でも、この一覧だけを写す。名前がずれると片方にだけ値が入るので、テストで両方にあることを確かめている。
    /// </summary>
    public static class YakimaTankRuntimeValues
    {
        /// <summary>走行。車両の Udon が受ける。</summary>
        public static readonly IReadOnlyList<string> Names = new[]
        {
            nameof(YakimaTankVehicle.mass),
            nameof(YakimaTankVehicle.driveTorque),
            nameof(YakimaTankVehicle.brakeTorque),
            nameof(YakimaTankVehicle.idleBrakeTorque),
            nameof(YakimaTankVehicle.maxForwardSpeed),
            nameof(YakimaTankVehicle.maxReverseSpeed),
            nameof(YakimaTankVehicle.maxTurnRate),
            nameof(YakimaTankVehicle.turnAcceleration),
            nameof(YakimaTankVehicle.centerOfMassOffset)
        };

        /// <summary>座席。座席の Udon が受ける。</summary>
        public static readonly IReadOnlyList<string> SeatNames = new[]
        {
            nameof(YakimaTankSeat.seatOffset)
        };

        /// <summary>操作（VR）。VR の入力の Udon が受ける。</summary>
        public static readonly IReadOnlyList<string> VRInputNames = new[]
        {
            nameof(YakimaTankVRInput.gripThreshold),
            nameof(YakimaTankVRInput.maxTwistAngle),
            nameof(YakimaTankVRInput.maxPushDistance),
            nameof(YakimaTankVRInput.reverseThreshold),
            nameof(YakimaTankVRInput.deadzone)
        };

        /// <summary>同期。同期の Udon が受ける。engineFullLoadSpeed は形式3の表示用回転数の計算にも使うので、演出側と同じ設定値を受ける。</summary>
        public static readonly IReadOnlyList<string> SyncNames = new[]
        {
            nameof(YakimaTankVehicleSync.sendInterval),
            nameof(YakimaTankVehicleSync.maxExtrapolation),
            nameof(YakimaTankVehicleSync.engineFullLoadSpeed)
        };

        /// <summary>接触。相手の履歴を持つ同期の Udon が受ける。</summary>
        public static readonly IReadOnlyList<string> ContactNames = new[]
        {
            nameof(YakimaTankVehicleSync.contactStopRate),
            nameof(YakimaTankVehicleSync.contactPushStrength),
            nameof(YakimaTankVehicleSync.contactMaxPushAcceleration)
        };

        /// <summary>砲塔・武器。武器の同期の Udon が受ける。</summary>
        public static readonly IReadOnlyList<string> WeaponNames = new[]
        {
            nameof(YakimaTankWeaponSync.turretTurnRate),
            nameof(YakimaTankWeaponSync.gunTurnRate),
            nameof(YakimaTankWeaponSync.gunPitchMin),
            nameof(YakimaTankWeaponSync.gunPitchMax),
            nameof(YakimaTankWeaponSync.shellSpeed),
            nameof(YakimaTankWeaponSync.shellGravity),
            nameof(YakimaTankWeaponSync.shellLifetime),
            nameof(YakimaTankWeaponSync.reloadTime),
            nameof(YakimaTankWeaponSync.damage)
        };

        /// <summary>HP・復活。生存の状態の Udon が受ける（1 発のダメージは撃つ側の武器が受ける）。</summary>
        public static readonly IReadOnlyList<string> LifeNames = new[]
        {
            nameof(YakimaTankLife.maxHealth),
            nameof(YakimaTankLife.respawnDelay)
        };

        /// <summary>
        /// 走行の演出（輪・履帯・エンジン音の数値の 13 項目。基本演出 SPEC の FX-TUN-01）。演出の Udon が受ける。
        /// 音・クリップ・Prefab・輪・対象は生成のときだけ反映するので、ここに入れない。
        /// </summary>
        public static readonly IReadOnlyList<string> EffectsNames = new[]
        {
            nameof(YakimaTankVehicleEffects.animateRoadWheels),
            nameof(YakimaTankVehicleEffects.leftWheelAxis),
            nameof(YakimaTankVehicleEffects.rightWheelAxis),
            nameof(YakimaTankVehicleEffects.invertLeftWheels),
            nameof(YakimaTankVehicleEffects.invertRightWheels),
            nameof(YakimaTankVehicleEffects.engineFullLoadSpeed),
            nameof(YakimaTankVehicleEffects.engineIdlePitch),
            nameof(YakimaTankVehicleEffects.engineFullPitch),
            nameof(YakimaTankVehicleEffects.engineIdleVolume),
            nameof(YakimaTankVehicleEffects.engineFullVolume),
            nameof(YakimaTankVehicleEffects.engineResponseSeconds),
            nameof(YakimaTankVehicleEffects.leftTrackCycleMeters),
            nameof(YakimaTankVehicleEffects.rightTrackCycleMeters)
        };

        /// <summary>値を受ける Udon の型と、その型が受ける名前の組。1 つの型が複数の組を受けることがある（同期の Udon は同期と接触）。</summary>
        public static readonly IReadOnlyList<KeyValuePair<Type, IReadOnlyList<string>>> Groups = new[]
        {
            new KeyValuePair<Type, IReadOnlyList<string>>(typeof(YakimaTankVehicle), Names),
            new KeyValuePair<Type, IReadOnlyList<string>>(typeof(YakimaTankSeat), SeatNames),
            new KeyValuePair<Type, IReadOnlyList<string>>(typeof(YakimaTankVRInput), VRInputNames),
            new KeyValuePair<Type, IReadOnlyList<string>>(typeof(YakimaTankVehicleSync), SyncNames),
            new KeyValuePair<Type, IReadOnlyList<string>>(typeof(YakimaTankVehicleSync), ContactNames),
            new KeyValuePair<Type, IReadOnlyList<string>>(typeof(YakimaTankWeaponSync), WeaponNames),
            new KeyValuePair<Type, IReadOnlyList<string>>(typeof(YakimaTankLife), LifeNames),
            new KeyValuePair<Type, IReadOnlyList<string>>(typeof(YakimaTankVehicleEffects), EffectsNames)
        };

        /// <summary>値を受ける Udon の型（重ならない）。</summary>
        public static IEnumerable<Type> Receivers => Groups.Select(group => group.Key).Distinct();

        /// <summary>設定から写す項目名（重なりなし。engineFullLoadSpeed は同期と演出の両方が受ける）。</summary>
        public static IEnumerable<string> AllNames => Groups.SelectMany(group => group.Value).Distinct();

        public static FieldInfo SettingsField(string name)
        {
            return typeof(YakimaTankSetupSettingsV0_8).GetField(name, BindingFlags.Public | BindingFlags.Instance);
        }

        public static FieldInfo VehicleField(string name)
        {
            return BehaviourField(typeof(YakimaTankVehicle), name);
        }

        public static FieldInfo BehaviourField(Type behaviour, string name)
        {
            return behaviour.GetField(name, BindingFlags.Public | BindingFlags.Instance);
        }

        /// <summary>編集モードで、Udon の proxy に書く（生成のとき）。型に合う名前の組だけを書く。</summary>
        public static void WriteToProxy(YakimaTankSetupSettingsV0_8 settings, UdonSharpBehaviour proxy)
        {
            foreach (string name in NamesFor(proxy.GetType()))
            {
                BehaviourField(proxy.GetType(), name).SetValue(proxy, SettingsField(name).GetValue(settings));
            }
        }

        /// <summary>
        /// Play 中に、実行中の Udon に書く（W2）。登録の前に書くと黙って捨てられるので、登録済みの UdonBehaviour に使う。
        /// </summary>
        public static void WriteToUdon(YakimaTankSetupSettingsV0_8 settings, UdonBehaviour behaviour)
        {
            foreach (string name in NamesFor(UdonSharpEditorUtility.GetUdonSharpBehaviourType(behaviour)))
            {
                behaviour.SetProgramVariable(name, SettingsField(name).GetValue(settings));
            }
        }

        public static IReadOnlyList<string> NamesFor(Type behaviour)
        {
            return Groups.Where(group => group.Key == behaviour).SelectMany(group => group.Value).ToList();
        }

        /// <summary>設定の、Play 中に再適用できる値の控え。</summary>
        internal static Dictionary<string, object> Read(YakimaTankSetupSettingsV0_8 settings)
        {
            return AllNames.ToDictionary(name => name, name => SettingsField(name).GetValue(settings));
        }

        /// <summary>値を受ける Udon のうち、車両にない型。</summary>
        internal static IEnumerable<Type> MissingReceivers(GameObject root)
        {
            return Receivers.Where(type => FindBehaviour(root, type) == null);
        }

        public static void Copy(YakimaTankSetupSettingsV0_8 from, YakimaTankSetupSettingsV0_8 to)
        {
            Copy(from, to, AllNames);
        }

        internal static void Copy(YakimaTankSetupSettingsV0_8 from, YakimaTankSetupSettingsV0_8 to, IEnumerable<string> names)
        {
            foreach (string name in names)
            {
                FieldInfo field = SettingsField(name);
                field.SetValue(to, field.GetValue(from));
            }
        }

        /// <summary>シーンの GameObject から、車両の UdonBehaviour を探す（子も含む）。</summary>
        public static UdonBehaviour FindVehicle(GameObject root)
        {
            return FindBehaviour(root, typeof(YakimaTankVehicle));
        }

        /// <summary>シーンの GameObject から、指定した U# の型の UdonBehaviour を探す（子も含む）。</summary>
        public static UdonBehaviour FindBehaviour(GameObject root, Type type)
        {
            if (root == null)
            {
                return null;
            }

            foreach (UdonBehaviour behaviour in root.GetComponentsInChildren<UdonBehaviour>(true))
            {
                if (UdonSharpEditorUtility.GetUdonSharpBehaviourType(behaviour) == type)
                {
                    return behaviour;
                }
            }

            return null;
        }

        public static T Get<T>(UdonBehaviour vehicle, string name)
        {
            object value = vehicle.GetProgramVariable(name);
            if (value is T typed)
            {
                return typed;
            }

            throw new InvalidOperationException($"車両の Udon の {name} を読めません（{value?.GetType().Name ?? "null"}）。");
        }
    }
}
