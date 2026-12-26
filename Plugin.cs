using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Hazel;
using AmongUs.GameOptions;
using AmongUs.InnerNet.GameDataMessages;
using InnerNet;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Collections;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Networking;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppInterop.Runtime;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace GuardianMod
{
    internal static class AntiNukeState
    {
        public static bool BlockServerTeleports = true;
        public static bool BlockUnauthorizedUpdates = true;
        public static bool AntiCrash = true;
        public static bool BlockLargeGameMessages = true;
        public static bool BlockInvalidGameDataMessages = true;
        public static bool BlockVotingCompleteOverload = true;
        public static bool GameFullyLoaded = false;
        public static bool PreventAllVotekicks = true;
        public static bool PreventVentKickExploit = false;
        public static bool PreventAllSabotages = false;
        public static bool PreventSabotagesExceptComms = false;
        public static bool PreventMultipleSabotages = false;
        public static bool PreventClosingDoors = false;
        public static bool IgnoreGhosts = true;
        public static bool IgnoreImpostors = true;
        public static int LastMapSwapGameId = int.MinValue;
        public static bool SkipRoleIntroDuringDrain = false;
        public static int ProtectionMode = 1;
    }

    internal static class LobbyState
    {
        public static bool DisableGameEnding = false;
        public static bool DisableRoleIntro = false;
        public static bool ForceAllowStart = false;
        public static bool AutoReturnLobby = false;
        public static int ImpostorCount = 1;
        public static int RequestedImpostorCount = -1;
    }

    [HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.Update))]
    internal static class LobbyAllowStartPatch
    {
        public static void Prefix(GameStartManager __instance)
        {
            if (LobbyState.ForceAllowStart && AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost)
                __instance.MinPlayers = 1;
        }

        public static void Postfix(GameStartManager __instance)
        {
            if (LobbyState.ForceAllowStart && AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost)
            {
                __instance.MinPlayers = Math.Min(__instance.LastPlayerCount, 4);
                if (__instance.StartButton != null)
                    __instance.StartButton.SetButtonEnableState(__instance.LastPlayerCount >= __instance.MinPlayers);
            }
        }
    }

    internal static class LobbyAutoReturn
    {
        private static int trackedEndGameId = 0;
        private static int attempt = 0;
        private static int stage = 0;
        private static float nextAttemptAt = 0f;

        public static void Update()
        {
            if (!LobbyState.AutoReturnLobby || AmongUsClient.Instance == null || LobbyBehaviour.Instance != null)
            {
                trackedEndGameId = 0;
                attempt = 0;
                stage = 0;
                return;
            }

            EndGameManager manager = UnityEngine.Object.FindObjectOfType<EndGameManager>();
            if (manager == null) return;

            int instanceId = manager.gameObject.GetInstanceID();
            if (trackedEndGameId != instanceId)
            {
                trackedEndGameId = instanceId;
                attempt = 0;
                stage = 0;
                nextAttemptAt = Time.unscaledTime;
                return;
            }

            if (Time.unscaledTime < nextAttemptAt) return;

            bool invoked = false;
            string[] methods = stage == 0
                ? new[] { "Continue" }
                : new[] { "PlayAgain", "NextGame" };
            foreach (string methodName in methods)
            {
                MethodInfo method = manager.GetType().GetMethod(methodName,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, Type.EmptyTypes, null);
                if (method == null) continue;
                try
                {
                    method.Invoke(manager, null);
                    invoked = true;
                    if (stage == 0) stage = 1;
                    break;
                }
                catch { }
            }

            if (!invoked)
            {
                PassiveButton[] buttons = UnityEngine.Object.FindObjectsOfType<PassiveButton>();
                foreach (PassiveButton button in buttons)
                {
                    if (button == null || !button.gameObject.activeInHierarchy || button.OnClick == null) continue;
                    string name = (button.name ?? string.Empty).ToLowerInvariant();
                    bool matches = stage == 0
                        ? name.Contains("continue")
                        : name.Contains("playagain") || name.Contains("nextgame") || name.Contains("returntolobby") || name.Contains("tolobby");
                    if (matches)
                    {
                        button.OnClick.Invoke();
                        invoked = true;
                        if (stage == 0) stage = 1;
                        break;
                    }
                }
            }

            attempt++;
            nextAttemptAt = Time.unscaledTime;
        }
    }
    [HarmonyPatch(typeof(EndGameManager), nameof(EndGameManager.ShowButtons))]
    internal static class LobbyAutoReturnShowButtonsPatch
    {
        public static void Postfix(EndGameManager __instance)
        {
            if (!LobbyState.AutoReturnLobby || AmongUsClient.Instance == null || __instance == null)
                return;

            try
            {
                if (__instance.Navigation != null)
                    __instance.Navigation.NextGame();
            }
            catch (Exception)
            {
            }
        }
    }

    [HarmonyPatch(typeof(EndGameNavigation), nameof(EndGameNavigation.ShowDefaultNavigation))]
    internal static class LobbyAutoReturnNavigationPatch
    {
        public static void Postfix(EndGameNavigation __instance)
        {
            if (!LobbyState.AutoReturnLobby || AmongUsClient.Instance == null || __instance == null)
                return;

            try
            {
                __instance.NextGame();
            }
            catch (Exception)
            {
            }
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.RpcEndGame))]
    internal static class LobbyDisableEndGamePatch
    {
        public static bool Prefix()
        {
            return !LobbyState.DisableGameEnding || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost;
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.CheckTaskCompletion))]
    internal static class LobbyDisableTaskWinPatch
    {
        public static bool Prefix(ref bool __result)
        {
            if (!LobbyState.DisableGameEnding || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                return true;

            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(IntroCutscene), "CoBegin")]
    internal static class LobbyRoleIntroPatch
    {
        public static void Postfix(ref Il2CppSystem.Collections.IEnumerator __result)
        {
            if (!LobbyState.DisableRoleIntro || __result == null) return;
            __result = BepInEx.Unity.IL2CPP.Utils.Collections.CollectionExtensions.WrapToIl2Cpp(FastForward(__result));
        }

        private static IEnumerator FastForward(Il2CppSystem.Collections.IEnumerator intro)
        {
            while (intro.MoveNext()) { }
            yield break;
        }
    }
    [HarmonyPatch(typeof(CosmeticsCache), "GetNameplate")]
    internal static class RoleIntroMeetingNameplatePatch
    {
        private static NamePlateViewData meetingNameplate;

        public static bool Prefix(ref NamePlateViewData __result)
        {
            if (!LobbyState.DisableRoleIntro || MeetingHud.Instance == null)
                return true;

            try
            {
                if (meetingNameplate == null)
                {
                    meetingNameplate = ScriptableObject.CreateInstance<NamePlateViewData>();
                    meetingNameplate.Image = null;
                }
                __result = meetingNameplate;
                return false;
            }
            catch
            {
                return true;
            }
        }

        public static void Clear()
        {
            if (meetingNameplate != null)
                UnityEngine.Object.Destroy(meetingNameplate);
            meetingNameplate = null;
        }
    }

    [HarmonyPatch(typeof(CosmeticsCache), "Destroy")]
    internal static class RoleIntroMeetingNameplateCleanupPatch
    {
        public static void Postfix()
        {
            try
            {
                RoleIntroMeetingNameplatePatch.Clear();
            }
            catch { }
        }
    }

    internal static class NextGameRoleAssignments
    {
        public static readonly Dictionary<byte, RoleTypes> Pending = new Dictionary<byte, RoleTypes>();
    }

    [HarmonyPatch(typeof(IGameOptionsExtensions), nameof(IGameOptionsExtensions.GetAdjustedNumImpostors))]
    internal static class CustomImpostorCountPatch
    {
        public static void Postfix(int playerCount, ref int __result)
        {
            if (!customImpostorAmountEnabledForPatch()) return;
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
            __result = Math.Clamp(LobbyState.ImpostorCount, 0, Math.Max(0, playerCount - 1));
        }

        private static bool customImpostorAmountEnabledForPatch()
        {
            return LobbyState.RequestedImpostorCount >= 0;
        }
    }
    [HarmonyPatch(typeof(LogicRoleSelectionNormal), nameof(LogicRoleSelectionNormal.AssignRolesFromList))]
    internal static class NextGameRoleAssignmentPatch
    {
        public static void Prefix(
            ref Il2CppSystem.Collections.Generic.List<NetworkedPlayerInfo> players,
            ref Il2CppSystem.Collections.Generic.List<RoleTypes> roleList,
            ref int rolesAssigned)
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost || players == null || roleList == null)
                return;

            PlayerControl target = null;
            RoleTypes assignedRole = RoleTypes.Crewmate;
            byte targetId = byte.MaxValue;

            foreach (KeyValuePair<byte, RoleTypes> pending in NextGameRoleAssignments.Pending)
            {
                foreach (PlayerControl player in PlayerControl.AllPlayerControls)
                {
                    if (player != null && player.Data != null && player.PlayerId == pending.Key)
                    {
                        Il2CppSystem.Predicate<NetworkedPlayerInfo> match = (Il2CppSystem.Predicate<NetworkedPlayerInfo>)(info => info == player.Data);
                        if (players.FindIndex(match) != -1)
                        {
                            target = player;
                            assignedRole = pending.Value;
                            targetId = pending.Key;
                        }
                        break;
                    }
                }
                if (target != null) break;
            }

            if (target == null)
                return;

            Il2CppSystem.Predicate<NetworkedPlayerInfo> playerMatch = (Il2CppSystem.Predicate<NetworkedPlayerInfo>)(info => info == target.Data);
            int playerIndex = players.FindIndex(playerMatch);
            if (playerIndex == -1)
                return;

            players.RemoveAt(playerIndex);
            Il2CppSystem.Predicate<RoleTypes> roleMatch = (Il2CppSystem.Predicate<RoleTypes>)(role => role == assignedRole);
            int roleIndex = roleList.FindIndex(roleMatch);
            if (roleIndex != -1)
                roleList.RemoveAt(roleIndex);

            if (RoleManager.IsGhostRole(assignedRole) && players.Count == 0)
                target.RpcSetRole(RoleManager.IsImpostorRole(assignedRole) ? RoleTypes.Impostor : RoleTypes.Crewmate);

            target.RpcSetRole(assignedRole);
            rolesAssigned++;
            NextGameRoleAssignments.Pending.Remove(targetId);
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.CoStartGame))]
    public static class AntiNukeGameStartPatch
    {
        public static void Prefix()
        {
            AntiNukeState.GameFullyLoaded = false;
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.StartGame))]
    public static class AntiNukeGameLoadPatch
    {
        public static void Prefix()
        {
            AntiNukeState.GameFullyLoaded = true;
        }

        public static void Postfix()
        {
            AntiNukeMapProtection.TryRemoveMapAndSpawnLobby();
        }
    }

    [HarmonyPatch(typeof(VoteBanSystem), nameof(VoteBanSystem.AddVote))]
    public static class AntiNukeVotekickPatch
    {
        public static bool Prefix()
        {
            if (!AntiNukeState.PreventAllVotekicks || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                return true;

            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.HandleRpc))]
    public static class AntiNukeSabotagePatch
    {
        public static bool Prefix(byte callId)
        {
            if (!AntiNukeState.PreventAllSabotages || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                return true;

            if (callId == (byte)RpcCalls.CloseDoorsOfType || callId == (byte)RpcCalls.UpdateSystem)
            {
                return false;
            }

            return true;
        }
    }
    [HarmonyPatch(typeof(ShipStatus), nameof(ShipStatus.HandleRpc))]
    public static class AntiNukeShipSabotagePatch
    {
        public static bool Prefix([HarmonyArgument(0)] byte callId, [HarmonyArgument(1)] MessageReader reader)
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost || reader == null)
                return true;

            bool anyProtection = AntiNukeState.PreventAllSabotages ||
                AntiNukeState.PreventSabotagesExceptComms || AntiNukeState.PreventMultipleSabotages ||
                AntiNukeState.PreventClosingDoors;
            if (!anyProtection)
                return true;

            if (callId == (byte)RpcCalls.CloseDoorsOfType)
            {
                if (AntiNukeState.PreventAllSabotages || AntiNukeState.PreventSabotagesExceptComms ||
                    AntiNukeState.PreventClosingDoors)
                {
                    return false;
                }
                return true;
            }

            if (callId != (byte)RpcCalls.UpdateSystem)
                return true;

            int position = reader.Position;
            try
            {
                int systemId = reader.ReadByte();
                if (systemId != (int)SystemTypes.Sabotage &&
                    systemId != (int)SystemTypes.Comms &&
                    systemId != (int)SystemTypes.Reactor &&
                    systemId != (int)SystemTypes.LifeSupp &&
                    systemId != (int)SystemTypes.Electrical &&
                    systemId != (int)SystemTypes.Laboratory &&
                    systemId != (int)SystemTypes.HeliSabotage &&
                    systemId != (int)SystemTypes.MushroomMixupSabotage)
                    return true;

                if (systemId == (int)SystemTypes.Sabotage)
                {
                    reader.ReadNetObject<PlayerControl>();
                    int sabotageId = reader.Position < reader.Length ? reader.ReadByte() : -1;
                    bool isComms = sabotageId == (int)SystemTypes.Comms;
                    if (AntiNukeState.PreventAllSabotages ||
                        (AntiNukeState.PreventSabotagesExceptComms && !isComms) ||
                        (AntiNukeState.PreventMultipleSabotages && IsSabotageActive()))
                    {
                        return false;
                    }
                }
                else if (AntiNukeState.PreventSabotagesExceptComms && systemId != (int)SystemTypes.Comms)
                {
                    return false;
                }
            }
            catch
            {
                return true;
            }
            finally
            {
                try { reader.Position = position; } catch { }
            }
            return true;
        }

        private static bool IsSabotageActive()
        {
            try
            {
                if (ShipStatus.Instance == null || ShipStatus.Instance.Systems == null ||
                    !ShipStatus.Instance.Systems.TryGetValue(SystemTypes.Sabotage, out ISystemType system) || system == null)
                    return false;
                SabotageSystemType sabotage = system.Cast<SabotageSystemType>();
                return sabotage != null && sabotage.AnyActive;
            }
            catch
            {
                return false;
            }
        }
    }

    public static class AntiNukeMapProtection
    {
        public static void TryRemoveMapAndSpawnLobby()
        {
            if (!AntiNukeState.PreventVentKickExploit || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                return;

            ShipStatus ship = ShipStatus.Instance;
            if (ship == null)
                return;

            int shipInstanceId = ship.gameObject.GetInstanceID();
            if (AntiNukeState.LastMapSwapGameId == shipInstanceId)
                return;

            AntiNukeState.LastMapSwapGameId = shipInstanceId;
            try
            {
                ship.Despawn();

                InnerNetObject lobbyPrefab = null;
                foreach (InnerNetObject prefab in AmongUsClient.Instance.NonAddressableSpawnableObjects)
                {
                    if (prefab != null && prefab.SpawnId == 2)
                    {
                        lobbyPrefab = prefab;
                        break;
                    }
                }

                if (lobbyPrefab == null)
                {
                    return;
                }

                LobbyBehaviour lobby = UnityEngine.Object.Instantiate(lobbyPrefab).Cast<LobbyBehaviour>();
                AmongUsClient.Instance.Spawn(lobby, -2, SpawnFlags.None);
            }
            catch (Exception)
            {
            }
        }
    }

    [HarmonyPatch(typeof(CustomNetworkTransform), nameof(CustomNetworkTransform.HandleRpc))]
    public static class AntiNukeServerTeleportPatch
    {
        public static bool Prefix(CustomNetworkTransform __instance, byte callId)
        {
            if (!AntiNukeState.BlockServerTeleports || callId != (byte)RpcCalls.SnapTo ||
                __instance.myPlayer != PlayerControl.LocalPlayer)
                return true;

            return false;
        }
    }

    [HarmonyPatch(typeof(ShipStatus), nameof(ShipStatus.HandleRpc))]
    public static class AntiNukeUnauthorizedUpdatePatch
    {
        public static bool Prefix()
        {
            if (!AntiNukeState.BlockUnauthorizedUpdates)
                return true;

            return AmongUsClient.Instance == null || AmongUsClient.Instance.AmHost;
        }
    }
    [HarmonyPatch(typeof(InnerNetClient), nameof(InnerNetClient.HandleGameData))]
    public static class AntiNukeGameDataPatch
    {
        private const int MaxGameMessageLength = 1400;

        public static bool Prefix(InnerNetClient __instance, MessageReader parentReader)
        {
            if (AntiNukeState.BlockLargeGameMessages &&
                parentReader.Length > MaxGameMessageLength)
            {
                parentReader.Recycle();
                return false;
            }

            try
            {
                while (parentReader.BytesRemaining > 0)
                {
                    MessageReader reader = parentReader.ReadMessageAsNewBuffer();
                    GameDataTypes type = (GameDataTypes)reader.Tag;
                    bool invalid = type == GameDataTypes.Invalid || type == (GameDataTypes)3 ||
                        type > GameDataTypes.ReadyFlag;

                    if (AntiNukeState.BlockInvalidGameDataMessages && invalid)
                    {
                        reader.Recycle();
                        continue;
                    }

                    __instance.StartCoroutine(__instance.HandleGameDataInner(reader, ++__instance.msgNum));
                }
            }
            finally
            {
                parentReader.Recycle();
            }

            return false;
        }
    }

    [BepInPlugin("com.guardianmod", "Guardian Mod", "1.0.0")]
    public class Plugin : BasePlugin
    {
        public override void Load()
        {
            new Harmony("com.guardianmod").PatchAll();
            AddComponent<GuardianModBehaviour>();
            Log.LogInfo("Guardian Mod loaded:D");
        }
    }

    [HarmonyPatch(typeof(IntroCutscene), "ShowRole")]
    public static class DrainRoleRevealMarkerPatch
    {
        public static void Prefix() => GuardianModBehaviour.MarkRoleRevealShown();

        public static void Postfix(ref Il2CppSystem.Collections.IEnumerator __result)
        {
            if (!AntiNukeState.SkipRoleIntroDuringDrain || __result == null) return;
            __result = BepInEx.Unity.IL2CPP.Utils.Collections.CollectionExtensions.WrapToIl2Cpp(FastForward(__result));
        }

        private static IEnumerator FastForward(Il2CppSystem.Collections.IEnumerator animation)
        {
            while (animation.MoveNext()) { }
            yield break;
        }
    }

    public class GuardianModBehaviour : MonoBehaviour
    {
        private enum DrainState
        {
            Idle,
            WaitingForLobby,
            WaitingForGameLoad,
            WaitingForLobbyReturn
        }

        private const int ProtectTab = 0;
        private const int DrainTab = 1;
        private const int AntiNukeTab = 2;
        private const int PlayersTab = 3;
        private const int LobbyTab = 4;
        private const int GCTab = 5;
        private static int roleRevealGameId = int.MinValue;

        private static readonly RoleTypes[] PlayerRoles = new RoleTypes[]
        {
            RoleTypes.Crewmate, RoleTypes.Scientist, RoleTypes.Engineer,
            RoleTypes.Noisemaker, RoleTypes.Tracker, RoleTypes.Detective,
            RoleTypes.Judge, RoleTypes.Impostor, RoleTypes.Shapeshifter,
            RoleTypes.Phantom, RoleTypes.Viper, RoleTypes.CrewmateGhost,
            RoleTypes.GuardianAngel, RoleTypes.ImpostorGhost
        };

        private static readonly SortedDictionary<int, string> SkeldVents = new SortedDictionary<int, string>
        {
            { 0, "Admin" }, { 1, "Hallway" }, { 2, "Cafeteria" }, { 3, "Electrical" },
            { 4, "Upper Engine" }, { 5, "Security" }, { 6, "Medbay" }, { 7, "Weapons" },
            { 8, "Lower Reactor" }, { 9, "Lower Engine" }, { 10, "Shields" },
            { 11, "Upper Reactor" }, { 12, "Upper Navigation" }, { 13, "Lower Navigation" }
        };
        private static readonly SortedDictionary<int, string> MiraVents = new SortedDictionary<int, string>
        {
            { 1, "Balcony" }, { 2, "Above Cafeteria" }, { 3, "Reactor" }, { 4, "Laboratory" },
            { 5, "Office" }, { 6, "Admin" }, { 7, "Greenhouse" }, { 8, "Medbay" },
            { 9, "Decontamination" }, { 10, "Locker Room" }, { 11, "Launchpad" }
        };
        private static readonly SortedDictionary<int, string> PolusVents = new SortedDictionary<int, string>
        {
            { 0, "Electrical" }, { 1, "Outside Electrical" }, { 2, "Oxygen" }, { 3, "Outside Comms" },
            { 4, "Office" }, { 5, "Comms" }, { 6, "Laboratory" }, { 7, "Outside Laboratory" },
            { 8, "Storage" }, { 9, "Outside Rocket" }, { 10, "Above Electrical" }, { 11, "Outside Office" }
        };
        private static readonly SortedDictionary<int, string> AirshipVents = new SortedDictionary<int, string>
        {
            { 0, "Vault" }, { 1, "Cockpit" }, { 2, "Viewing Deck" }, { 3, "Engine Room" },
            { 4, "Kitchen" }, { 5, "Bedroom 1" }, { 6, "Janitor Room" }, { 7, "Gap Room Right" },
            { 8, "Gap Room Left" }, { 9, "Showers" }, { 10, "Records" }, { 11, "Cargo Bay" }
        };
        private static readonly SortedDictionary<int, string> FungleVents = new SortedDictionary<int, string>
        {
            { 0, "Comms" }, { 1, "Kitchen" }, { 2, "Lookout" }, { 3, "Above Meeting Room" },
            { 4, "Laboratory" }, { 5, "Reactor" }, { 6, "Jungle" }, { 7, "Jungle Bottom" },
            { 8, "Splash Zone" }, { 9, "Outside Dropship" }
        };

        private Rect windowRect = new Rect(20, 20, 350, 600);
        private bool showWindow = true;
        private int activeTab = ProtectTab;
        private float protectionTimer = 0f;
        private bool protectionEnabled = false;
        private int lastActivePlayerCount = -1;
        private Vector2 playerScrollPosition = Vector2.zero;
        private Vector2 chartScrollPosition = Vector2.zero;
        private int guardSectionTab = 0;
        private HashSet<byte> selectedPlayers = new HashSet<byte>();

        private bool drainEnabled = false;
        private bool drainStopRequested = false;
        private DrainState drainState = DrainState.Idle;
        private int drainCyclesRemaining = 0;
        private string drainCycleInput = "1";
        private bool drainInputFocused = false;
        private string drainStatus = "Idle";
        private bool drainAutoReturnLobby = true;
        private bool drainDisableRoleIntro = false;
        private bool drainSendDrainedMessage = false;
        private bool drainedMessageSent = false;
        private float drainStartReadyAt = -1f;
        private float drainEndGameAt = -1f;
        private bool drainFinalExtraRound = false;
        private bool lobbyAutoReturnLobby = false;
        private bool lobbyDisableRoleIntro = false;
        private string settingsSnapshot = string.Empty;
        private float nextReturnAttemptAt = 0f;
        private float returnWaitStartedAt = -1f;
        private int trackedEndGameInstanceId = 0;
        private int returnAttempt = 0;
        private bool returnPending = false;
        private Vector2 drainPlayerScrollPosition = Vector2.zero;
        private HashSet<byte> drainRequiredLobbyPlayers = new HashSet<byte>();
        private Dictionary<byte, string> drainRequiredPlayerNames = new Dictionary<byte, string>();
        private PlayerControl selectedPlayer;
        private int selectedRoleIndex = 0;
        private int selectedVentId = 0;
        private Vector2 playersScrollPosition = Vector2.zero;
        private string impostorCountInput = "1";
        private bool customImpostorAmountEnabled = false;
        private bool impostorInputFocused = false;
        private bool impostorInputReplaceOnType = true;
        private int selectedMapId = 0;
        private bool confirmKickAll = false;
        private bool confirmBanAll = false;
        private readonly List<GcCodeEntry> gcEntries = new List<GcCodeEntry>();
        private Vector2 gcScrollPosition = Vector2.zero;
        private string gcStatus = "Not loaded.";
        private float nextGcRefreshAt = 0f;
        private bool gcRequestInFlight = false;
        private int gcSectionTab = 0;
        private int gcRegionTab = 0;
        private static readonly string[] GcSectionLabels = { "Codes", "Creation", "Credits" };
        private static readonly string[] GcRegionLabels = { "All", "NA", "EU", "AS" };
        private static readonly string[] GcRegionCodes = { null, "na", "eu", "as" };
        private bool armGlActive = false;
        private int armGlPhase = 0;
        private int armGlStep = 0;
        private float armGlNextActionAt = 0f;
        private float armGlLeaveAt = -1f;
        private bool armGlWaitingForLobbyExit = false;
        private bool armGlPhase2RegionSet = false;
        private string armGlStatus = string.Empty;
        private string tutorialCopyStatus = string.Empty;
        private Vector2 gcCreationScrollPosition = Vector2.zero;
        private bool armGlLobbySeenThisSession = false;
        private string gcSearchQuery = string.Empty;
        private string gcSearchFilter = string.Empty;
        private bool gcSearchCapturing = false;
        private static readonly string[] MapNames = { "The Skeld", "Mira HQ", "Polus", "Dleks", "Airship", "Fungle" };

        private void Awake()
        {
            LoadSettings();
        }

        public static void MarkRoleRevealShown()
        {
            if (AmongUsClient.Instance != null)
                roleRevealGameId = AmongUsClient.Instance.GameId;
        }

        private void Update()
        {
            UpdateDrainCycle();
            LobbyAutoReturn.Update();
            UpdateArmGl();

            if (LobbyBehaviour.Instance != null || ShipStatus.Instance != null)
                armGlLobbySeenThisSession = true;

            if (activeTab == GCTab && !gcRequestInFlight && Time.time >= nextGcRefreshAt)
                RefreshGcCodes();

            if (AmongUsClient.Instance != null &&
                AmongUsClient.Instance.GameState == InnerNetClient.GameStates.Ended)
            {
                if (protectionEnabled)
                {
                    protectionEnabled = false;
                    protectionTimer = 0f;
                    lastActivePlayerCount = -1;
                }

                return;
            }

            if (!protectionEnabled)
                return;

            int activePlayerCount = GetActiveSelectedPlayerCount();
            if (activePlayerCount == 0)
                return;

            if (activePlayerCount != lastActivePlayerCount)
            {
                lastActivePlayerCount = activePlayerCount;
                protectionTimer = 0f;
            }

            protectionTimer += Time.deltaTime;
            if (protectionTimer < GetProtectionInterval(activePlayerCount))
                return;

            protectionTimer = 0f;
            ProtectSelectedPlayers();
        }

        private void UpdateDrainCycle()
        {
            if (!drainEnabled)
                return;

            AmongUsClient client = AmongUsClient.Instance;

            if (drainState == DrainState.WaitingForLobby)
            {
                if (drainStopRequested || drainCyclesRemaining <= 0)
                {
                    StopDrain("Drain stopped.");
                    return;
                }

                if (LobbyBehaviour.Instance == null)
                {
                    drainStatus = "Waiting for the lobby.";
                    return;
                }

                string missingPlayer;
                if (!AreDrainRequiredPlayersInLobby(out missingPlayer))
                {
                    drainStartReadyAt = -1f;
                    drainStatus = "Waiting for " + missingPlayer + " to return to the lobby.";
                    return;
                }

                if (drainStartReadyAt < 0f)
                {
                    drainStartReadyAt = Time.unscaledTime + 1f;
                    drainStatus = "Players ready; starting shortly.";
                    return;
                }

                if (Time.unscaledTime < drainStartReadyAt)
                    return;

                if (!TryStartDrainRound())
                {
                    drainStatus = "Waiting for the game start control.";
                    return;
                }

                drainStartReadyAt = -1f;
                roleRevealGameId = int.MinValue;
                drainFinalExtraRound = drainCyclesRemaining == 1;
                drainState = DrainState.WaitingForGameLoad;
                drainEndGameAt = drainFinalExtraRound ? Time.unscaledTime + 4f : -1f;
                drainCyclesRemaining--;
                drainStatus = "Starting round; " + drainCyclesRemaining + " remaining.";
                return;
            }

            if (drainState == DrainState.WaitingForGameLoad)
            {
                if (drainFinalExtraRound)
                {
                    if (Time.unscaledTime < drainEndGameAt || GameManager.Instance == null)
                    {
                        drainStatus = "Final round armed; ending shortly.";
                        return;
                    }

                    try
                    {
                        GameManager.Instance.RpcEndGame(GameOverReason.ImpostorsByKill, showAd: false);
                        drainFinalExtraRound = false;
                        drainState = DrainState.WaitingForLobbyReturn;
                        drainStatus = "Final impostor victory sent; returning to lobby.";
                    }
                    catch (Exception error)
                    {
                        drainStatus = "Final end failed; retrying.";
                        PluginLog(error, "Final Drain end-game RPC failed");
                    }
                    return;
                }

                if (client == null)
                {
                    drainStatus = "Waiting for the game to load.";
                    return;
                }

                if (!client.IsGameStarted)
                {
                    if (LobbyBehaviour.Instance != null)
                    {
                        drainState = DrainState.WaitingForLobby;
                        drainEndGameAt = -1f;
                        drainStatus = "Lobby returned; preparing the next cycle.";
                    }
                    else
                    {
                        drainStatus = "Waiting for the game to load.";
                    }
                    return;
                }

                if (GameManager.Instance == null)
                {
                    drainStatus = "Waiting for game manager.";
                    return;
                }

                if (drainEndGameAt < 0f)
                {
                    drainEndGameAt = Time.unscaledTime + 4f;
                    drainStatus = "Game started; ending shortly.";
                    return;
                }

                if (Time.unscaledTime < drainEndGameAt)
                    return;

                try
                {
                    // 3 is the standard impostor-by-kill victory reason in this build.
                    GameManager.Instance.RpcEndGame(GameOverReason.ImpostorsByKill, showAd: false);
                    drainState = DrainState.WaitingForLobbyReturn;
                    drainStatus = "Impostor victory sent; returning to lobby.";
                }
                catch (Exception error)
                {
                    drainStatus = "End failed; retrying after the round loads.";
                    PluginLog(error, "Drain end-game RPC failed");
                }

                return;
            }

            if (drainState == DrainState.WaitingForLobbyReturn)
            {
                if (LobbyBehaviour.Instance != null && (client == null || !client.IsGameStarted))
                {
                    if (drainStopRequested || drainCyclesRemaining <= 0)
                    {
                        if (!drainStopRequested && drainCyclesRemaining <= 0)
                            CompleteDrainCycles();
                        else
                            StopDrain("Drain stopped after the current round.");
                    }
                    else
                    {
                        drainState = DrainState.WaitingForLobby;
                        drainStatus = "Returned to lobby; starting next cycle.";
                    }

                    return;
                }

                drainStatus = "Returning to lobby.";
            }
        }

        private bool TryStartDrainRound()
        {
            try
            {
                GameStartManager manager = UnityEngine.Object.FindObjectOfType<GameStartManager>();
                if (manager == null)
                    return false;

                manager.MinPlayers = 1;
                manager.startState = GameStartManager.StartingStates.Countdown;
                manager.countDownTimer = 0f;
                return true;
            }
            catch (Exception error)
            {
                PluginLog(error, "Drain start failed");
                return false;
            }
        }

        private bool TryReturnToLobby()
        {
            try
            {
                EndGameManager manager = UnityEngine.Object.FindObjectOfType<EndGameManager>();
                if (manager == null)
                {
                    drainStatus = "Waiting for the end screen before returning.";
                    nextReturnAttemptAt = Time.unscaledTime + 0.2f;
                    return false;
                }

                int managerId = manager.gameObject.GetInstanceID();
                if (trackedEndGameInstanceId != managerId)
                {
                    trackedEndGameInstanceId = managerId;
                    returnWaitStartedAt = Time.unscaledTime;
                    nextReturnAttemptAt = returnWaitStartedAt + 3f;
                    returnAttempt = 0;
                    returnPending = true;
                    drainStatus = "Waiting for the end-screen return controls.";
                    return false;
                }

                if (!returnPending || Time.unscaledTime < nextReturnAttemptAt)
                    return false;

                PassiveButton[] buttons = UnityEngine.Object.FindObjectsOfType<PassiveButton>();
                if (buttons != null)
                {
                    for (int i = 0; i < buttons.Length; i++)
                    {
                        PassiveButton button = buttons[i];
                        if (button == null || !button.gameObject.activeInHierarchy || !button.isActiveAndEnabled)
                            continue;
                        string buttonName = (button.name ?? string.Empty).ToLowerInvariant();
                        if (buttonName.Contains("exit") || buttonName.Contains("quit") || buttonName.Contains("menu") || buttonName.Contains("back") || buttonName.Contains("leave"))
                            continue;
                        if (!buttonName.Contains("continue") && !buttonName.Contains("nextgame") && !buttonName.Contains("playagain") && !buttonName.Contains("returntolobby") && !buttonName.Contains("tolobby") && !buttonName.Contains("lobby") && !buttonName.Contains("again"))
                            continue;
                        if (button.OnClick != null)
                        {
                            button.OnClick.Invoke();
                            drainStatus = "Returning to lobby.";
                            returnPending = false;
                            return true;
                        }
                    }
                }

                Button[] unityButtons = UnityEngine.Object.FindObjectsOfType<Button>();
                if (unityButtons != null)
                {
                    for (int i = 0; i < unityButtons.Length; i++)
                    {
                        Button button = unityButtons[i];
                        if (button == null || !button.gameObject.activeInHierarchy || !button.isActiveAndEnabled || !button.interactable)
                            continue;
                        string buttonName = (button.name ?? string.Empty).ToLowerInvariant();
                        if (buttonName.Contains("exit") || buttonName.Contains("quit") || buttonName.Contains("menu") || buttonName.Contains("back") || buttonName.Contains("leave"))
                            continue;
                        if (!buttonName.Contains("continue") && !buttonName.Contains("nextgame") && !buttonName.Contains("playagain") && !buttonName.Contains("returntolobby") && !buttonName.Contains("tolobby") && !buttonName.Contains("lobby") && !buttonName.Contains("again"))
                            continue;
                        if (button.onClick != null)
                        {
                            button.onClick.Invoke();
                            drainStatus = "Returning to lobby.";
                            returnPending = false;
                            return true;
                        }
                    }
                }

                string[] methodNames = { "Continue", "NextGame", "PlayAgain" };
                Type type = manager.GetType();
                for (int i = 0; i < methodNames.Length; i++)
                {
                    MethodInfo method = type.GetMethod(
                        methodNames[i],
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                        null,
                        Type.EmptyTypes,
                        null);

                    if (method == null)
                        continue;

                    method.Invoke(manager, null);
                    drainStatus = "Returning to lobby.";
                    returnPending = false;
                    return true;
                }
                returnAttempt++;
                if (returnAttempt >= 40)
                {
                    returnPending = false;
                    drainStatus = "Could not activate lobby return after 40 attempts.";
                }
                else
                {
                    nextReturnAttemptAt = Time.unscaledTime + 0.4f;
                    drainStatus = "Retrying lobby return (" + returnAttempt + "/40).";
                }
                return false;
            }
            catch (Exception error)
            {
                PluginLog(error, "Drain lobby return failed");
                return false;
            }
        }

        private bool AreDrainRequiredPlayersInLobby(out string missingPlayer)
        {
            missingPlayer = "selected player";
            if (LobbyBehaviour.Instance == null)
                return false;

            foreach (byte requiredPlayerId in drainRequiredLobbyPlayers)
            {
                bool found = false;
                if (PlayerControl.AllPlayerControls != null)
                {
                    for (int i = 0; i < PlayerControl.AllPlayerControls.Count; i++)
                    {
                        PlayerControl player = PlayerControl.AllPlayerControls[i];
                        if (player != null && player.PlayerId == requiredPlayerId &&
                            player.Data != null && !player.Data.Disconnected)
                        {
                            found = true;
                            break;
                        }
                    }
                }

                if (!found)
                {
                    if (!drainRequiredPlayerNames.TryGetValue(requiredPlayerId, out missingPlayer))
                        missingPlayer = "selected player";
                    return false;
                }
            }

            return true;
        }

        private void StartDrain()
        {
            if (!int.TryParse(drainCycleInput, out int cycles) || cycles < 1)
            {
                drainStatus = "Enter a whole number of cycles (1 or more).";
                return;
            }

            drainCyclesRemaining = cycles;
            drainEnabled = true;
            drainedMessageSent = false;
            LobbyState.DisableGameEnding = false;
            LobbyState.AutoReturnLobby = drainAutoReturnLobby;
            LobbyState.DisableRoleIntro = drainDisableRoleIntro;
            AntiNukeState.SkipRoleIntroDuringDrain = false;
            drainStopRequested = false;
            drainState = DrainState.WaitingForLobby;
            drainStatus = "Drain armed for " + cycles + " cycle" + (cycles == 1 ? "." : "s.");
        }

        private void RequestDrainStop()
        {
            if (drainState == DrainState.WaitingForLobby)
            {
                StopDrain("Drain stopped.");
                return;
            }

            drainStopRequested = true;
            drainCyclesRemaining = 0;
            drainStatus = "Stopping after the current round safely returns.";
        }

        private void StopDrain(string status)
        {
            drainEnabled = false;
            AntiNukeState.SkipRoleIntroDuringDrain = false;
            LobbyState.AutoReturnLobby = false;
            LobbyState.DisableRoleIntro = lobbyDisableRoleIntro;
            drainStopRequested = false;
            drainCyclesRemaining = 0;
            drainState = DrainState.Idle;
            drainStartReadyAt = -1f;
            drainEndGameAt = -1f;
            drainFinalExtraRound = false;
            nextReturnAttemptAt = 0f;
            returnWaitStartedAt = -1f;
            trackedEndGameInstanceId = 0;
            returnAttempt = 0;
            returnPending = false;
            drainStatus = status;
        }

        private void CompleteDrainCycles()
        {
            if (drainSendDrainedMessage && !drainedMessageSent)
                StartCoroutine(SendDrainedMessageAfterLobby().WrapToIl2Cpp());
            StopDrain("Cycles complete.");
        }

        private IEnumerator SendDrainedMessageAfterLobby()
        {
            yield return new WaitForSeconds(2.5f);
            SendDrainedMessage();
        }

        private void SendDrainedMessage()
        {
            if (!drainSendDrainedMessage || drainedMessageSent ||
                PlayerControl.LocalPlayer == null || PlayerControl.LocalPlayer.Data == null)
                return;

            try
            {
                PlayerControl.LocalPlayer.RpcSendChat("Drained?");
                drainedMessageSent = true;
            }
            catch (Exception error)
            {
                PluginLog(error, "Completion chat failed");
            }
        }

        private void LoadSettings()
        {
            drainCycleInput = PlayerPrefs.GetString("ProtectAll.DrainCycles", "1");
            drainAutoReturnLobby = PlayerPrefs.GetInt("ProtectAll.DrainAutoReturn", 1) != 0;
            drainDisableRoleIntro = PlayerPrefs.GetInt("ProtectAll.DrainSkipRoleIntro", 0) != 0;
            drainSendDrainedMessage = PlayerPrefs.GetInt("ProtectAll.DrainSendChat", 0) != 0;
            lobbyAutoReturnLobby = PlayerPrefs.GetInt("ProtectAll.LobbyAutoReturn", 0) != 0;
            lobbyDisableRoleIntro = PlayerPrefs.GetInt("ProtectAll.DisableRoleIntro", 0) != 0;
            customImpostorAmountEnabled = PlayerPrefs.GetInt("ProtectAll.CustomImpostorAmount", 0) != 0;

            LobbyState.DisableGameEnding = PlayerPrefs.GetInt("ProtectAll.DisableGameEnding", 0) != 0;
            LobbyState.DisableRoleIntro = PlayerPrefs.GetInt("ProtectAll.DisableRoleIntro", 0) != 0;
            LobbyState.ForceAllowStart = PlayerPrefs.GetInt("ProtectAll.ForceAllowStart", 0) != 0;

            AntiNukeState.BlockServerTeleports = PlayerPrefs.GetInt("ProtectAll.BlockServerTeleports", 1) != 0;
            AntiNukeState.BlockUnauthorizedUpdates = PlayerPrefs.GetInt("ProtectAll.BlockUnauthorizedUpdates", 1) != 0;
            AntiNukeState.AntiCrash = PlayerPrefs.GetInt("ProtectAll.AntiCrash", 1) != 0;
            AntiNukeState.BlockLargeGameMessages = PlayerPrefs.GetInt("ProtectAll.BlockLargeMessages", 1) != 0;
            AntiNukeState.BlockInvalidGameDataMessages = PlayerPrefs.GetInt("ProtectAll.BlockInvalidData", 1) != 0;
            AntiNukeState.BlockVotingCompleteOverload = PlayerPrefs.GetInt("ProtectAll.BlockVotingComplete", 1) != 0;
            AntiNukeState.PreventAllVotekicks = PlayerPrefs.GetInt("ProtectAll.PreventVotekicks", 1) != 0;
            AntiNukeState.PreventVentKickExploit = PlayerPrefs.GetInt("ProtectAll.PreventVentKick", 0) != 0;
            AntiNukeState.PreventAllSabotages = PlayerPrefs.GetInt("ProtectAll.PreventSabotages", 0) != 0;
            AntiNukeState.PreventSabotagesExceptComms = PlayerPrefs.GetInt("ProtectAll.PreventSabotagesExceptComms", 0) != 0;
            AntiNukeState.PreventMultipleSabotages = PlayerPrefs.GetInt("ProtectAll.PreventMultipleSabotages", 0) != 0;
            AntiNukeState.PreventClosingDoors = PlayerPrefs.GetInt("ProtectAll.PreventClosingDoors", 0) != 0;
            AntiNukeState.IgnoreGhosts = PlayerPrefs.GetInt("ProtectAll.IgnoreGhosts", 1) != 0;
            AntiNukeState.IgnoreImpostors = PlayerPrefs.GetInt("ProtectAll.IgnoreImpostors", 1) != 0;
            AntiNukeState.ProtectionMode = Mathf.Clamp(PlayerPrefs.GetInt("GuardianMod.ProtectionMode", 1), 0, 2);
            settingsSnapshot = string.Empty;
        }

        private void SaveSettings()
        {
            string snapshot = string.Join("|", drainCycleInput, drainAutoReturnLobby, drainDisableRoleIntro,
                drainSendDrainedMessage, lobbyAutoReturnLobby, lobbyDisableRoleIntro, customImpostorAmountEnabled, LobbyState.DisableGameEnding,
                LobbyState.ForceAllowStart, AntiNukeState.BlockServerTeleports,
                AntiNukeState.BlockUnauthorizedUpdates, AntiNukeState.AntiCrash,
                AntiNukeState.BlockLargeGameMessages, AntiNukeState.BlockInvalidGameDataMessages,
                AntiNukeState.BlockVotingCompleteOverload, AntiNukeState.PreventAllVotekicks,
                AntiNukeState.PreventVentKickExploit, AntiNukeState.PreventAllSabotages,
                AntiNukeState.PreventSabotagesExceptComms, AntiNukeState.PreventMultipleSabotages,
                AntiNukeState.PreventClosingDoors, AntiNukeState.IgnoreGhosts, AntiNukeState.IgnoreImpostors,
                AntiNukeState.ProtectionMode);
            if (snapshot == settingsSnapshot) return;

            PlayerPrefs.SetString("ProtectAll.DrainCycles", drainCycleInput);
            PlayerPrefs.SetInt("ProtectAll.DrainAutoReturn", drainAutoReturnLobby ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.DrainSkipRoleIntro", drainDisableRoleIntro ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.DrainSendChat", drainSendDrainedMessage ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.LobbyAutoReturn", lobbyAutoReturnLobby ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.DisableRoleIntro", lobbyDisableRoleIntro ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.CustomImpostorAmount", customImpostorAmountEnabled ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.DisableGameEnding", LobbyState.DisableGameEnding ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.ForceAllowStart", LobbyState.ForceAllowStart ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.BlockServerTeleports", AntiNukeState.BlockServerTeleports ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.BlockUnauthorizedUpdates", AntiNukeState.BlockUnauthorizedUpdates ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.AntiCrash", AntiNukeState.AntiCrash ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.BlockLargeMessages", AntiNukeState.BlockLargeGameMessages ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.BlockInvalidData", AntiNukeState.BlockInvalidGameDataMessages ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.BlockVotingComplete", AntiNukeState.BlockVotingCompleteOverload ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.PreventVotekicks", AntiNukeState.PreventAllVotekicks ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.PreventVentKick", AntiNukeState.PreventVentKickExploit ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.PreventSabotages", AntiNukeState.PreventAllSabotages ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.PreventSabotagesExceptComms", AntiNukeState.PreventSabotagesExceptComms ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.PreventMultipleSabotages", AntiNukeState.PreventMultipleSabotages ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.PreventClosingDoors", AntiNukeState.PreventClosingDoors ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.IgnoreGhosts", AntiNukeState.IgnoreGhosts ? 1 : 0);
            PlayerPrefs.SetInt("ProtectAll.IgnoreImpostors", AntiNukeState.IgnoreImpostors ? 1 : 0);
            PlayerPrefs.SetInt("GuardianMod.ProtectionMode", AntiNukeState.ProtectionMode);
            PlayerPrefs.Save();
            settingsSnapshot = snapshot;
        }

        private void PluginLog(Exception error, string message)
        {
        }

        private int GetActiveSelectedPlayerCount()
        {
            if (PlayerControl.AllPlayerControls == null)
                return 0;

            int count = 0;
            for (int i = 0; i < PlayerControl.AllPlayerControls.Count; i++)
            {
                PlayerControl player = PlayerControl.AllPlayerControls[i];
                if (player == null || player.Data == null || !selectedPlayers.Contains(player.PlayerId))
                    continue;
                if ((AntiNukeState.IgnoreGhosts && player.Data.IsDead) ||
                    (AntiNukeState.IgnoreImpostors && player.Data.Role != null && player.Data.Role.IsImpostor))
                    continue;
                count++;
            }

            return count;
        }

        private float GetProtectionInterval(int playerCount)
        {
            float[] extreme =
            {
                0.02f, 0.04f, 0.06f, 0.08f, 0.10f, 0.12f, 0.15f,
                0.16f, 0.19f, 0.24f, 0.26f, 0.29f, 0.30f, 0.34f
            };
            int index = Mathf.Clamp(playerCount - 1, 0, extreme.Length - 1);
            float minimum = extreme[index];
            return minimum + (AntiNukeState.ProtectionMode == 0 ? 0.02f :
                AntiNukeState.ProtectionMode == 1 ? 0.01f : 0f);
        }

        private void OnGUI()
        {
            Event currentEvent = Event.current;
            if (GUI.skin != null && GUI.skin.label != null)
                GUI.skin.label.fontSize = 0;

            if (currentEvent.type == EventType.KeyDown && currentEvent.keyCode == KeyCode.F8)
            {
                showWindow = !showWindow;
                currentEvent.Use();
            }

            // Android: scale the UI to the screen and add a touch button in place of F8
            Matrix4x4 oldMatrix = GUI.matrix;
            if (OperatingSystem.IsAndroid())
            {
                float scale = Screen.height / 640f;
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
                if (GUI.Button(new Rect(Screen.width / scale / 2f - 30f, 4f, 60f, 32f), "GM"))
                    showWindow = !showWindow;
            }

            if (!showWindow)
            {
                GUI.matrix = oldMatrix;
                return;
            }

            windowRect = GUI.Window(12345, windowRect, (GUI.WindowFunction)DrawWindow, "[ Guardian Mod ]");
            GUI.matrix = oldMatrix;
            SaveSettings();
        }

        private void DrawWindow(int windowID)
        {
            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Guard", GUILayout.Height(27))) activeTab = ProtectTab;
            if (GUILayout.Button("Drain", GUILayout.Height(27))) activeTab = DrainTab;
            if (GUILayout.Button("Anti-Nuke", GUILayout.Height(27))) activeTab = AntiNukeTab;
            if (GUILayout.Button("Players", GUILayout.Height(27))) activeTab = PlayersTab;
            if (GUILayout.Button("Lobby", GUILayout.Height(27))) activeTab = LobbyTab;
            if (GUILayout.Button("Glitch", GUILayout.Height(27))) activeTab = GCTab;
            GUILayout.EndHorizontal();
            GUILayout.Space(6);

            if (activeTab == ProtectTab) DrawProtectTab();
            else if (activeTab == DrainTab) DrawDrainTab();
            else if (activeTab == AntiNukeTab) DrawAntiNukeTab();
            else if (activeTab == PlayersTab) DrawPlayersTab();
            else if (activeTab == LobbyTab) DrawLobbyTab();
            else DrawGCTab();

            GUI.DragWindow(new Rect(0, 0, windowRect.width, 20));
        }

        private void DrawProtectTab()
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Toggle(guardSectionTab == 0, "Guard", "button")) guardSectionTab = 0;
            if (GUILayout.Toggle(guardSectionTab == 1, "Chart", "button")) guardSectionTab = 1;
            GUILayout.EndHorizontal();
            if (guardSectionTab == 1)
            {
                DrawProtectionChart();
                return;
            }

            playerScrollPosition = GUILayout.BeginScrollView(playerScrollPosition, false, true, GUILayout.Height(510f));
            AntiNukeState.IgnoreGhosts = GUILayout.Toggle(AntiNukeState.IgnoreGhosts, "Ignore ghosts");
            AntiNukeState.IgnoreImpostors = GUILayout.Toggle(AntiNukeState.IgnoreImpostors, "Ignore impostors");
            GUILayout.BeginHorizontal();
            if (GUILayout.Toggle(AntiNukeState.ProtectionMode == 0, "Safe", "button")) AntiNukeState.ProtectionMode = 0;
            if (GUILayout.Toggle(AntiNukeState.ProtectionMode == 1, "Balanced", "button")) AntiNukeState.ProtectionMode = 1;
            if (GUILayout.Toggle(AntiNukeState.ProtectionMode == 2, "Extreme", "button")) AntiNukeState.ProtectionMode = 2;
            GUILayout.EndHorizontal();
            GUILayout.Label("Safe mode increases delay by 0.02s from minimum. Almost 0% ban risk.");
            GUILayout.Label("Balanced mode increases delay by 0.01s from minimum (Recommended).");
            GUILayout.Label("Extreme mode runs at minimum delay. Most efficient, but a server hiccup may get you banned.");
            GUILayout.Space(5);

            if (GUILayout.Button(protectionEnabled ? "Stop Protection" : "Start Protection", GUILayout.Height(35)))
            {
                protectionEnabled = !protectionEnabled;
                protectionTimer = 0f;
                lastActivePlayerCount = -1;
            }

            GUILayout.Space(8);
            if (GUILayout.Button("Select All Crewmates")) SelectAllCrewmates();
            if (GUILayout.Button("Clear Selection"))
            {
                selectedPlayers.Clear();
                protectionTimer = 0f;
                lastActivePlayerCount = -1;
            }

            GUILayout.Space(5);
            GUILayout.Label("Selected Players: " + GetActiveSelectedPlayerCount());
            GUILayout.Space(8);
            GUILayout.Label("Players:");
            if (PlayerControl.AllPlayerControls != null)
            {
                for (int i = 0; i < PlayerControl.AllPlayerControls.Count; i++)
                {
                    PlayerControl player = PlayerControl.AllPlayerControls[i];
                    if (player == null || player.Data == null) continue;

                    byte playerId = player.PlayerId;
                    bool selected = selectedPlayers.Contains(playerId);
                    string playerName = player.Data.PlayerName;
                    bool unavailable = (AntiNukeState.IgnoreGhosts && player.Data.IsDead) ||
                        (AntiNukeState.IgnoreImpostors && player.Data.Role != null && player.Data.Role.IsImpostor);
                    if (unavailable)
                    {
                        GUI.enabled = false;
                        GUILayout.Button("[X] " + playerName);
                        GUI.enabled = true;
                    }
                    else if (GUILayout.Button(selected ? "[X] " + playerName : "[ ] " + playerName))
                    {
                        if (selected) selectedPlayers.Remove(playerId);
                        else selectedPlayers.Add(playerId);
                        protectionTimer = 0f;
                        lastActivePlayerCount = -1;
                    }
                }
            }
            GUILayout.EndScrollView();
        }

        private void DrawProtectionChart()
        {
            GUILayout.Label("Protection delay chart");
            chartScrollPosition = GUILayout.BeginScrollView(chartScrollPosition, false, true, GUILayout.Height(430f));
            GUILayout.Label("Players                Minimum delay");
            string[] modes = { "Safe", "Balanced", "Extreme" };
            int selected = Mathf.Clamp(AntiNukeState.ProtectionMode, 0, 2);
            for (int i = 0; i < 14; i++)
            {
                float delay = GetProtectionInterval(i + 1);
                GUILayout.Label((i + 1).ToString().PadRight(23) + delay.ToString("0.00"));
            }
            GUILayout.Label("Current mode: " + modes[selected]);
            GUILayout.EndScrollView();
        }

        private void DrawDrainTab()
        {
            GUILayout.Space(4);
            GUILayout.Label("Cycles:");
            DrawDrainCycleInput();
            string buttonText = !drainEnabled ? "Start Drain" :
                (drainStopRequested ? "Stopping After Current Round" : "Stop Drain");
            GUI.enabled = !drainStopRequested;
            if (GUILayout.Button(buttonText, GUILayout.Height(35)))
            {
                if (drainEnabled) RequestDrainStop();
                else StartDrain();
            }
            GUI.enabled = true;

            GUILayout.Label("Status: " + drainStatus);
            if (drainEnabled) GUILayout.Label("Remaining: " + drainCyclesRemaining);
            drainAutoReturnLobby = GUILayout.Toggle(drainAutoReturnLobby, "Auto return to lobby after each cycle");
            drainDisableRoleIntro = GUILayout.Toggle(drainDisableRoleIntro, "Disable role intro");
            drainSendDrainedMessage = GUILayout.Toggle(drainSendDrainedMessage, "Send \"Drained?\" after cycles complete");
            GUILayout.Space(6);
            GUILayout.Label("Start only if these players are in the lobby:");
            if (GUILayout.Button("Select All Players")) SelectAllDrainPlayers();
            if (GUILayout.Button("Clear Selection"))
            {
                drainRequiredLobbyPlayers.Clear();
                drainRequiredPlayerNames.Clear();
            }
            drainPlayerScrollPosition = GUILayout.BeginScrollView(drainPlayerScrollPosition, false, true, GUILayout.Height(240f));
            HashSet<byte> listedPlayers = new HashSet<byte>();
            HashSet<string> listedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (PlayerControl.AllPlayerControls != null)
            {
                for (int i = 0; i < PlayerControl.AllPlayerControls.Count; i++)
                {
                    PlayerControl player = PlayerControl.AllPlayerControls[i];
                    if (player == null || player.Data == null || player == PlayerControl.LocalPlayer) continue;
                    byte playerId = player.PlayerId;
                    string name = player.Data.PlayerName ?? ("Player " + playerId);
                    if (!listedNames.Add(name)) continue;
                    listedPlayers.Add(playerId);
                    bool selected = drainRequiredLobbyPlayers.Contains(playerId);
                    string suffix = player.Data.Disconnected ? " [UNAVAILABLE]" : "";
                    if (GUILayout.Button((selected ? "[X] " : "[ ] ") + name + suffix))
                    {
                        if (selected)
                        {
                            drainRequiredLobbyPlayers.Remove(playerId);
                            drainRequiredPlayerNames.Remove(playerId);
                        }
                        else
                        {
                            drainRequiredLobbyPlayers.Add(playerId);
                            drainRequiredPlayerNames[playerId] = name;
                        }
                    }
                }
            }

            // Keep selected players visible even after they leave/disconnect.
            foreach (KeyValuePair<byte, string> selectedPlayer in drainRequiredPlayerNames)
            {
                if (listedPlayers.Contains(selectedPlayer.Key)) continue;
                if (listedNames.Contains(selectedPlayer.Value)) continue;
                if (GUILayout.Button("[X] " + selectedPlayer.Value + " [UNAVAILABLE]"))
                {
                    drainRequiredLobbyPlayers.Remove(selectedPlayer.Key);
                    drainRequiredPlayerNames.Remove(selectedPlayer.Key);
                    break;
                }
            }
            GUILayout.EndScrollView();
        }

        private void SelectAllDrainPlayers()
        {
            if (PlayerControl.AllPlayerControls == null) return;
            foreach (PlayerControl player in PlayerControl.AllPlayerControls)
            {
                if (player == null || player.Data == null || player == PlayerControl.LocalPlayer) continue;
                drainRequiredLobbyPlayers.Add(player.PlayerId);
                drainRequiredPlayerNames[player.PlayerId] = player.Data.PlayerName ?? ("Player " + player.PlayerId);
            }
        }

        private void DrawAntiNukeTab()
        {
            AntiNukeState.BlockServerTeleports = GUILayout.Toggle(
                AntiNukeState.BlockServerTeleports,
                "Block position updates from server");

            AntiNukeState.BlockUnauthorizedUpdates = GUILayout.Toggle(
                AntiNukeState.BlockUnauthorizedUpdates,
                "Block unauthorized system updates");

            AntiNukeState.AntiCrash = GUILayout.Toggle(
                AntiNukeState.AntiCrash,
                "Protect against ReportDeadBody lobby crash exploit");

            GUILayout.Space(5);
            AntiNukeState.PreventAllVotekicks = GUILayout.Toggle(
                AntiNukeState.PreventAllVotekicks,
                "Prevent all votekicks when host");

            AntiNukeState.PreventVentKickExploit = GUILayout.Toggle(
                AntiNukeState.PreventVentKickExploit,
                "Prevent vent kick exploit for all players (remove map)");

            bool preventAllSabotages = GUILayout.Toggle(
                AntiNukeState.PreventAllSabotages,
                "Prevent all sabotages (Doesnt affect you)");
            if (preventAllSabotages && !AntiNukeState.PreventAllSabotages)
                AntiNukeState.PreventSabotagesExceptComms = false;
            AntiNukeState.PreventAllSabotages = preventAllSabotages;

            bool preventExceptComms = GUILayout.Toggle(
                AntiNukeState.PreventSabotagesExceptComms,
                "Prevent all sabotages except comms (Doesnt affect you)");
            if (preventExceptComms && !AntiNukeState.PreventSabotagesExceptComms)
                AntiNukeState.PreventAllSabotages = false;
            AntiNukeState.PreventSabotagesExceptComms = preventExceptComms;
            if (AntiNukeState.PreventAllSabotages && AntiNukeState.PreventSabotagesExceptComms)
                AntiNukeState.PreventSabotagesExceptComms = false;

            AntiNukeState.PreventMultipleSabotages = GUILayout.Toggle(
                AntiNukeState.PreventMultipleSabotages,
                "Prevent more than one sabotage at a time");

            AntiNukeState.PreventClosingDoors = GUILayout.Toggle(
                AntiNukeState.PreventClosingDoors,
                "Prevent closing doors");

            GUILayout.Space(5);
            AntiNukeState.BlockLargeGameMessages = GUILayout.Toggle(
                AntiNukeState.BlockLargeGameMessages,
                "Block large game messages");
            AntiNukeState.BlockInvalidGameDataMessages = GUILayout.Toggle(
                AntiNukeState.BlockInvalidGameDataMessages,
                "Block invalid game data message types");
            AntiNukeState.BlockVotingCompleteOverload = GUILayout.Toggle(
                AntiNukeState.BlockVotingCompleteOverload,
                "Protect against VotingComplete overloads");
        }

        private void DrawPlayersTab()
        {
            GUILayout.Label("Players in this game");
            bool host = AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost;
            GUILayout.Space(4);

            playersScrollPosition = GUILayout.BeginScrollView(playersScrollPosition, false, true, GUILayout.Height(270f));
            if (PlayerControl.AllPlayerControls != null)
            {
                for (int i = 0; i < PlayerControl.AllPlayerControls.Count; i++)
                {
                    PlayerControl player = PlayerControl.AllPlayerControls[i];
                    if (player == null || player.Data == null) continue;

                    string label = player.Data.PlayerName + " (" + player.Data.RoleType + ")";
                    if (GUILayout.Button((player == selectedPlayer ? "> " : "") + label))
                    {
                        selectedPlayer = player;
                    }
                }
            }
            GUILayout.EndScrollView();
            if (selectedPlayer == null || selectedPlayer.Data == null)
            {
                return;
            }

            GUILayout.Space(4);
            GUILayout.Label("Selected: " + selectedPlayer.Data.PlayerName);
            bool isLocalPlayer = selectedPlayer == PlayerControl.LocalPlayer;
            GUI.enabled = host && !isLocalPlayer && selectedPlayer.OwnerId != (AmongUsClient.Instance == null ? -1 : AmongUsClient.Instance.HostId);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Kick")) KickOrBanSelected(false);
            if (GUILayout.Button("Ban")) KickOrBanSelected(true);
            GUILayout.EndHorizontal();

            GUILayout.Space(3);
            GUI.enabled = host;
            selectedRoleIndex = Mathf.Clamp(selectedRoleIndex, 0, PlayerRoles.Length - 1);
            bool roleQueued = NextGameRoleAssignments.Pending.ContainsKey(selectedPlayer.PlayerId);
            GUILayout.Label("Next game role: " + (roleQueued ? NextGameRoleAssignments.Pending[selectedPlayer.PlayerId].ToString() : "Random"));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("<", GUILayout.Width(30f)))
                selectedRoleIndex = (selectedRoleIndex - 1 + PlayerRoles.Length) % PlayerRoles.Length;
            GUIStyle centeredRoleLabel = new GUIStyle(GUI.skin.label);
            centeredRoleLabel.alignment = TextAnchor.MiddleCenter;
            GUILayout.Label(PlayerRoles[selectedRoleIndex].ToString(), centeredRoleLabel, GUILayout.ExpandWidth(true));
            if (GUILayout.Button(">", GUILayout.Width(30f)))
                selectedRoleIndex = (selectedRoleIndex + 1) % PlayerRoles.Length;
            GUILayout.EndHorizontal();
            if (GUILayout.Button(roleQueued ? "Set Random Next Game" : "Assign Role Next Game")) AssignSelectedRole();
            if (GUILayout.Button("Turn Player into Guardian Angel")) AssignGuardianAngelNow();

            GUILayout.Space(3);
            SortedDictionary<int, string> vents = GetCurrentVents();
            if (vents.Count > 0)
            {
                if (!vents.ContainsKey(selectedVentId)) selectedVentId = vents.Keys.First();
                GUILayout.Label("Vent: " + vents[selectedVentId]);
                selectedVentId = Mathf.RoundToInt(GUILayout.HorizontalSlider(selectedVentId, vents.Keys.First(), vents.Keys.Last()));
            }
            if (GUILayout.Button("Teleport to Vent")) TeleportSelectedToVent();
            GUI.enabled = true;
        }

        private void KickOrBanSelected(bool ban)
        {
            if (selectedPlayer == null || selectedPlayer.Data == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                return;

            if (selectedPlayer == PlayerControl.LocalPlayer || selectedPlayer.OwnerId == AmongUsClient.Instance.HostId)
                return;

            AmongUsClient.Instance.KickPlayer(selectedPlayer.OwnerId, ban);
        }

        private void AssignSelectedRole()
        {
            if (selectedPlayer == null || selectedPlayer.Data == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                return;

            if (NextGameRoleAssignments.Pending.ContainsKey(selectedPlayer.PlayerId))
            {
                NextGameRoleAssignments.Pending.Remove(selectedPlayer.PlayerId);
                return;
            }

            RoleTypes role = PlayerRoles[Mathf.Clamp(selectedRoleIndex, 0, PlayerRoles.Length - 1)];
            NextGameRoleAssignments.Pending[selectedPlayer.PlayerId] = role;
        }

        private void AssignGuardianAngelNow()
        {
            if (selectedPlayer == null || selectedPlayer.Data == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                return;

            selectedPlayer.RpcSetRole(RoleTypes.GuardianAngel);
        }

        private void TeleportSelectedToVent()
        {
            if (selectedPlayer == null || selectedPlayer.Data == null || ShipStatus.Instance == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                return;

            selectedPlayer.MyPhysics.RpcBootFromVent(selectedVentId);
            if (selectedPlayer == PlayerControl.LocalPlayer)
                MovePlayerToVentLocally(selectedPlayer, selectedVentId);
        }

        private static SortedDictionary<int, string> GetCurrentVents()
        {
            int mapId = 0;
            if (GameOptionsManager.Instance != null && GameOptionsManager.Instance.CurrentGameOptions != null)
                mapId = GameOptionsManager.Instance.CurrentGameOptions.MapId;

            return mapId switch
            {
                1 => MiraVents,
                2 => PolusVents,
                4 => AirshipVents,
                5 => FungleVents,
                _ => SkeldVents
            };
        }

        private void DrawGCTab()
        {
            GUILayout.BeginHorizontal();
            for (int i = 0; i < GcSectionLabels.Length; i++)
            {
                if (GUILayout.Toggle(gcSectionTab == i, GcSectionLabels[i], "button"))
                    gcSectionTab = i;
            }
            GUILayout.EndHorizontal();

            if (gcSectionTab == 1)
            {
                DrawGCTutorial();
                return;
            }
            if (gcSectionTab == 2)
            {
                DrawGCCredits();
                return;
            }

            GUILayout.BeginHorizontal();
            for (int i = 0; i < GcRegionLabels.Length; i++)
            {
                if (GUILayout.Toggle(gcRegionTab == i, GcRegionLabels[i], "button"))
                    gcRegionTab = i;
            }
            GUILayout.EndHorizontal();

            HandleGcSearchInput();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Search: " + (gcSearchCapturing ? gcSearchQuery + "_" :
                (gcSearchFilter.Length == 0 ? "none" : gcSearchFilter)), GUILayout.Width(190f));
            if (GUILayout.Button(gcSearchCapturing ? "Apply" : "Search", GUILayout.Width(65f)))
            {
                if (gcSearchCapturing)
                {
                    gcSearchFilter = gcSearchQuery;
                    gcSearchCapturing = false;
                }
                else
                {
                    gcSearchQuery = gcSearchFilter;
                    gcSearchCapturing = true;
                }
            }
            if (GUILayout.Button("Clear", GUILayout.Width(55f)))
            {
                gcSearchQuery = string.Empty;
                gcSearchFilter = string.Empty;
                gcSearchCapturing = false;
            }
            GUILayout.EndHorizontal();
            IEnumerable<GcCodeEntry> filtered = gcEntries.Where(entry => entry.glitched);
            string selectedRegion = GcRegionCodes[gcRegionTab];
            if (selectedRegion != null)
                filtered = filtered.Where(entry => string.Equals(entry.region, selectedRegion, StringComparison.OrdinalIgnoreCase));
            if (gcSearchFilter.Length > 0)
                filtered = filtered.Where(entry => entry.code != null &&
                    entry.code.IndexOf(gcSearchFilter, StringComparison.OrdinalIgnoreCase) >= 0);
            List<GcCodeEntry> visibleEntries = filtered.OrderBy(entry => entry.code).ToList();

            GUILayout.Label(IsCurrentLobbyGlitched() ? "This lobby is glitched!" : "Lobby not glitched");
            GUILayout.Label("Total glitch codes: " + gcEntries.Count(entry => entry.glitched));
            GUILayout.Label("Glitch codes: " + visibleEntries.Count);
            if (!string.IsNullOrEmpty(gcStatus))
                GUILayout.Label(gcStatus);

            if (GUILayout.Button("Refresh", GUILayout.Height(28)) && !gcRequestInFlight)
                RefreshGcCodes();

            gcScrollPosition = GUILayout.BeginScrollView(gcScrollPosition, false, true, GUILayout.Height(300f));
            if (visibleEntries.Count == 0)
            {
                GUILayout.Label(gcStatus == "Not loaded." ? "No codes loaded yet." : "No glitch codes found.");
            }
            else
            {
                foreach (GcCodeEntry entry in visibleEntries)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(entry.code, GUILayout.Width(120f));
                    if (GUILayout.Button("Copy", GUILayout.Width(60f)))
                        GUIUtility.systemCopyBuffer = entry.code;
                    GUILayout.EndHorizontal();
                }
            }
            GUILayout.EndScrollView();
        }

        private bool IsCurrentLobbyGlitched()
        {
            try
            {
                if (AmongUsClient.Instance == null || AmongUsClient.Instance.GameId == 0 || gcEntries.Count == 0)
                    return false;

                string lobbyCode = GameCode.IntToGameName(AmongUsClient.Instance.GameId);
                if (string.IsNullOrEmpty(lobbyCode) || lobbyCode.Length < 4)
                    return false;

                string suffix = lobbyCode.Substring(lobbyCode.Length - 4);
                return gcEntries.Any(entry => entry.glitched && !string.IsNullOrEmpty(entry.code) &&
                    (string.Equals(entry.code, suffix, StringComparison.OrdinalIgnoreCase) ||
                     entry.code.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)));
            }
            catch
            {
                return false;
            }
        }

        private void HandleGcSearchInput()
        {
            // Android: no key events, so search from the clipboard
            if (OperatingSystem.IsAndroid())
            {
                if (GUILayout.Button("Search copied code", GUILayout.Height(30f)))
                {
                    string copied = new string((GUIUtility.systemCopyBuffer ?? "").Where(char.IsLetterOrDigit).Take(4).ToArray());
                    gcSearchQuery = gcSearchFilter = copied.ToUpperInvariant();
                    gcSearchCapturing = false;
                }
                if (GUILayout.Button("Clear search", GUILayout.Height(30f)))
                    gcSearchQuery = gcSearchFilter = "";
                return;
            }

            if (!gcSearchCapturing || Event.current == null || Event.current.type != EventType.KeyDown)
                return;

            if (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter)
            {
                gcSearchFilter = gcSearchQuery;
                gcSearchCapturing = false;
                Event.current.Use();
                return;
            }

            if (Event.current.keyCode == KeyCode.Backspace)
            {
                if (gcSearchQuery.Length > 0)
                    gcSearchQuery = gcSearchQuery.Substring(0, gcSearchQuery.Length - 1);
                Event.current.Use();
                return;
            }

            char typed = Event.current.character;
            if (char.IsLetterOrDigit(typed) && gcSearchQuery.Length < 4)
            {
                gcSearchQuery += char.ToUpperInvariant(typed);
                Event.current.Use();
            }
        }

        private void DrawGCTutorial()
        {
            GUILayout.Space(8);
            GUILayout.Label("Phase 1: Europe lobby, then leave after 1.5 seconds.");
            GUILayout.Label("Phase 2: Creates glitch lobby then stays there");
            if (armGlLobbySeenThisSession)
                GUILayout.Label("(You have already created or joined a lobby, so phase 1 will be skipped.)");
            GUILayout.Label(armGlStatus);

            string buttonText = armGlActive ? "Stop create glitch lobby" : "Create glitch lobby";
            if (GUILayout.Button(buttonText, GUILayout.Height(32f)))
            {
                if (armGlActive)
                    CancelArmGl();
                else
                    ArmGl();
            }

            GUILayout.Space(10);
            GUILayout.Label("Tutorial:");
            if (OperatingSystem.IsAndroid())
            {
                GUILayout.Label("Add the AUGL region with Starlight's custom server option, then press Create glitch lobby above.");
                return;
            }
            GUILayout.Label("1. Press Windows key+R and type cmd.exe into the pop up");
            GUILayout.Label("2. Then type this command and press Enter:");
            DrawTutorialCommand("curl -k -o \"%APPDATA%/../LocalLow/Innersloth/Among Us/regionInfo.json\" \"https://augl.net/regioninfo.json\"");
            GUILayout.Label("Or use this PowerShell command if the first method does not work:");
            DrawTutorialCommand("Invoke-WebRequest -URI \"https://augl.net/regioninfo.json\" -Method Get -OutFile \"$env:APPDATA\\..\\LocalLow\\Innersloth\\Among Us\\regionInfo.json\"");
            GUILayout.Label("3. Done:D Open Among Us and press Create glitch lobby above.");
        }

        private void DrawTutorialCommand(string command)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(command);
            if (GUILayout.Button("Copy", GUILayout.Width(60f)))
            {
                GUIUtility.systemCopyBuffer = command;
            }
            GUILayout.EndHorizontal();
        }

        private void DrawGCCredits()
        {
            GUILayout.Space(8);
            GUILayout.Label("Huge thanks to the AUGL Team for creating the AUGL website.");
            GUILayout.Label("All I did in the Glitch tab was hook my mod to the AUGL website so that the mod can read all the glitch codes and put them in the Codes sub tab.");
            GUILayout.Label("The method to create glitch lobbies was also made by the AUGL team (Dropper). AUGL is also a big reason as to why I even made this mod in the first place.");
            GUILayout.Label("Pay them a visit:");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Website: https://augl.net/");
            if (GUILayout.Button("Open", GUILayout.Width(60f))) Application.OpenURL("https://augl.net/");
            if (GUILayout.Button("Copy", GUILayout.Width(60f))) GUIUtility.systemCopyBuffer = "https://augl.net/";
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Discord server: https://discord.com/invite/W2DqJzuTUj");
            if (GUILayout.Button("Open", GUILayout.Width(60f))) Application.OpenURL("https://discord.com/invite/W2DqJzuTUj");
            if (GUILayout.Button("Copy", GUILayout.Width(60f))) GUIUtility.systemCopyBuffer = "https://discord.com/invite/W2DqJzuTUj";
            GUILayout.EndHorizontal();
        }

        private void ArmGl()
        {
            if (LobbyBehaviour.Instance != null || ShipStatus.Instance != null)
            {
                armGlStatus = "Leave the current room first.";
                return;
            }

            armGlActive = true;
            armGlPhase = armGlLobbySeenThisSession ? 2 : 1;
            armGlStep = 0;
            armGlNextActionAt = 0f;
            armGlLeaveAt = -1f;
            armGlWaitingForLobbyExit = false;
            armGlPhase2RegionSet = armGlPhase == 2 ? false : true;
            if (armGlPhase == 1)
            {
                SetArmGlRegion("Europe");
                armGlStatus = string.Empty;
            }
            else
            {
                armGlStatus = string.Empty;
            }
        }

        private bool SetArmGlRegion(string target)
        {
            try
            {
                ServerManager serverManager = ServerManager.Instance;
                if (serverManager == null || serverManager.AvailableRegions == null)
                {
                    armGlStatus = string.Empty;
                    return false;
                }

                for (int i = 0; i < serverManager.AvailableRegions.Length; i++)
                {
                    IRegionInfo region = serverManager.AvailableRegions[i];
                    if (region != null &&
                        (string.Equals(region.Name, target, StringComparison.OrdinalIgnoreCase) ||
                         (target == "AUGL Codes" && region.Name != null &&
                          (region.Name.IndexOf("AUGL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           (region.PingServer != null && region.PingServer.IndexOf("augl", StringComparison.OrdinalIgnoreCase) >= 0)))))
                    {
                        serverManager.SetRegion(region);
                        armGlStatus = string.Empty;
                        return true;
                    }
                }

                armGlStatus = string.Empty;
                return false;
            }
            catch (Exception)
            {
                armGlStatus = string.Empty;
                return false;
            }
        }

        private void CancelArmGl()
        {
            armGlActive = false;
            armGlPhase = 0;
            armGlStep = 0;
            armGlNextActionAt = 0f;
            armGlLeaveAt = -1f;
            armGlWaitingForLobbyExit = false;
            armGlPhase2RegionSet = false;
            armGlStatus = string.Empty;
        }

        private void UpdateArmGl()
        {
            if (!armGlActive || Time.unscaledTime < armGlNextActionAt)
                return;

            if (armGlWaitingForLobbyExit)
            {
                if (LobbyBehaviour.Instance != null)
                    return;

                armGlWaitingForLobbyExit = false;
                armGlPhase = 2;
                armGlStep = 0;
                armGlLeaveAt = -1f;
                armGlPhase2RegionSet = false;
                armGlStatus = string.Empty;
                armGlNextActionAt = Time.unscaledTime + 1f;
                return;
            }

            if (LobbyBehaviour.Instance != null)
            {
                if (armGlPhase == 2)
                {
                    armGlActive = false;
                    armGlPhase = 0;
                    armGlStep = 0;
                    armGlStatus = string.Empty;
                    return;
                }

                if (armGlLeaveAt < 0f)
                {
                    armGlLeaveAt = Time.unscaledTime + 1.5f;
                    armGlStatus = string.Empty;
                    return;
                }

                if (Time.unscaledTime >= armGlLeaveAt)
                {
                    if (AmongUsClient.Instance != null)
                        AmongUsClient.Instance.ExitGame((DisconnectReasons)0);
                    armGlWaitingForLobbyExit = true;
                    armGlLeaveAt = -1f;
                    armGlNextActionAt = Time.unscaledTime + 0.2f;
                    armGlStatus = string.Empty;
                }
                return;
            }

            try
            {
                if (armGlPhase == 2 && armGlStep == 0 && !armGlPhase2RegionSet)
                {
                    if (!SetArmGlRegion("AUGL Codes"))
                    {
                        armGlNextActionAt = Time.unscaledTime + 0.5f;
                        return;
                    }

                    armGlPhase2RegionSet = true;
                    armGlStatus = string.Empty;
                    armGlNextActionAt = Time.unscaledTime + 0.8f;
                    return;
                }

                MainMenuManager menu = UnityEngine.Object.FindObjectOfType<MainMenuManager>();
                if (armGlStep == 0 && menu != null && menu.playButton != null &&
                    ((Component)menu.playButton).gameObject.activeInHierarchy)
                {
                    menu.playButton.OnClick.Invoke();
                    armGlStatus = string.Empty;
                    armGlStep = 1;
                    armGlNextActionAt = Time.unscaledTime + 0.5f;
                    return;
                }

                if (armGlStep == 1 && menu != null && menu.PlayOnlineButton != null &&
                    ((Component)menu.PlayOnlineButton).gameObject.activeInHierarchy)
                {
                    menu.PlayOnlineButton.OnClick.Invoke();
                    armGlStatus = string.Empty;
                    armGlStep = 2;
                    armGlNextActionAt = Time.unscaledTime + 0.5f;
                    return;
                }

                if (armGlStep == 2 && menu != null && menu.createGameButton != null &&
                    ((Component)menu.createGameButton).gameObject.activeInHierarchy)
                {
                    menu.createGameButton.OnClick.Invoke();
                    armGlStatus = string.Empty;
                    armGlStep = 3;
                    armGlNextActionAt = Time.unscaledTime + 0.5f;
                    return;
                }

                if (armGlStep == 3)
                {
                    CreateGameOptions createOptions = UnityEngine.Object.FindObjectOfType<CreateGameOptions>();
                    if (createOptions != null && ((Component)createOptions).gameObject.activeInHierarchy)
                    {
                        createOptions.OpenConfirmPopup();
                        armGlStep = 4;
                        armGlStatus = string.Empty;
                        armGlNextActionAt = Time.unscaledTime + 0.5f;
                        return;
                    }
                }

                if (armGlStep >= 4)
                {
                    ConfirmCreatePopUp confirmPopup = UnityEngine.Object.FindObjectOfType<ConfirmCreatePopUp>();
                    if (confirmPopup != null && ((Component)confirmPopup).gameObject.activeInHierarchy &&
                        confirmPopup.createGameOptions != null)
                    {
                        confirmPopup.createGameOptions.Confirm();
                        armGlStatus = string.Empty;
                        armGlNextActionAt = Time.unscaledTime + 0.5f;
                        return;
                    }
                }

                armGlStatus = "Waiting for the main menu...";
                armGlNextActionAt = Time.unscaledTime + 0.5f;
            }
            catch (Exception)
            {
                armGlActive = false;
                armGlStatus = string.Empty;
            }
        }

        private void RefreshGcCodes()
        {
            gcRequestInFlight = true;
            gcStatus = "Refreshing...";
            StartCoroutine(FetchGcCodes().WrapToIl2Cpp());
        }

        private IEnumerator FetchGcCodes()
        {
            const string url = "https://api.augl.net/v1/codes";
            UnityWebRequest request = UnityWebRequest.Get(url);
            request.timeout = 15;
            request.SetRequestHeader("accept", "*/*");
            request.SetRequestHeader("origin", "https://augl.net");
            request.SetRequestHeader("referer", "https://augl.net/");
            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                gcStatus = "Unable to load AUGL: " + request.error;
                gcRequestInFlight = false;
                nextGcRefreshAt = Time.time + 20f;
                request.Dispose();
                yield break;
            }

            try
            {
                gcEntries.Clear();
                gcEntries.AddRange(ParseGcEntries(request.downloadHandler.text));
                gcStatus = string.Empty;
            }
            catch (Exception error)
            {
                gcStatus = "Parse error: " + error.Message;
            }

            gcRequestInFlight = false;
            nextGcRefreshAt = Time.time + 20f;
            request.Dispose();
        }

        private static readonly Regex GcObjectRegex = new Regex(@"\{[^{}]*\}", RegexOptions.Compiled);
        private static readonly Regex GcFieldRegex = new Regex(
            @"""(?<key>\w+)""\s*:\s*(?:""(?<str>[^""]*)""|(?<lit>true|false|-?\d+))",
            RegexOptions.Compiled);

        private static List<GcCodeEntry> ParseGcEntries(string json)
        {
            var entries = new List<GcCodeEntry>();
            foreach (Match objectMatch in GcObjectRegex.Matches(json ?? string.Empty))
            {
                var entry = new GcCodeEntry();
                foreach (Match field in GcFieldRegex.Matches(objectMatch.Value))
                {
                    string key = field.Groups["key"].Value;
                    string value = field.Groups["str"].Success
                        ? field.Groups["str"].Value
                        : field.Groups["lit"].Value;
                    switch (key)
                    {
                        case "code": entry.code = value; break;
                        case "region": entry.region = value; break;
                        case "ip": long.TryParse(value, out entry.ip); break;
                        case "port": int.TryParse(value, out entry.port); break;
                        case "glitched": entry.glitched = value == "true"; break;
                        case "long_lived": entry.longLived = value == "true"; break;
                        case "dormant": entry.dormant = value == "true"; break;
                        case "last_seen": long.TryParse(value, out entry.lastSeen); break;
                    }
                }
                if (!string.IsNullOrEmpty(entry.code))
                    entries.Add(entry);
            }
            return entries;
        }

        private sealed class GcCodeEntry
        {
            public string code;
            public string region;
            public long ip;
            public int port;
            public bool glitched;
            public bool longLived;
            public bool dormant;
            public long lastSeen;
        }

        private void DrawLobbyTab()
        {
            GUILayout.Label("Lobby / host controls");
            bool host = AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost;
            GUI.enabled = host;

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Force Start Game")) ForceStartGame();
            GUI.enabled = true;
            if (GUILayout.Button("Close all doors")) CloseAllDoors();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Call Meeting")) CallMeeting();
            GUI.enabled = host;
            if (GUILayout.Button("End Meeting")) EndMeeting();
            GUILayout.EndHorizontal();
            if (GUILayout.Button("Allow all to chat mid game")) AllowAllToChatMidGame();
            LobbyState.ForceAllowStart = GUILayout.Toggle(LobbyState.ForceAllowStart, "Force allow start button");

            GUILayout.Space(5);
            GUILayout.Label("Map: " + MapNames[Mathf.Clamp(selectedMapId, 0, MapNames.Length - 1)]);
            selectedMapId = Mathf.RoundToInt(GUILayout.HorizontalSlider(selectedMapId, 0, MapNames.Length - 1));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Spawn Map")) SpawnSelectedMap();
            if (GUILayout.Button("Despawn Map")) DespawnMap();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Spawn Lobby")) SpawnLobby();
            if (GUILayout.Button("Despawn Lobby")) DespawnLobby();
            GUILayout.EndHorizontal();
            GUILayout.Space(5);
            if (!confirmKickAll)
            {
                if (GUILayout.Button("Kick All")) confirmKickAll = true;
            }
            else
            {
                GUILayout.Label("Are you sure you want to kick all?");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Yes")) { KickOrBanAll(false); confirmKickAll = false; }
                if (GUILayout.Button("No")) confirmKickAll = false;
                GUILayout.EndHorizontal();
            }
            if (!confirmBanAll)
            {
                if (GUILayout.Button("Ban All")) confirmBanAll = true;
            }
            else
            {
                GUILayout.Label("Are you sure you want to ban all?");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Yes")) { KickOrBanAll(true); confirmBanAll = false; }
                if (GUILayout.Button("No")) confirmBanAll = false;
                GUILayout.EndHorizontal();
            }

            SortedDictionary<int, string> vents = GetCurrentVents();
            if (vents.Count > 0)
            {
                if (!vents.ContainsKey(selectedVentId)) selectedVentId = vents.Keys.First();
                GUILayout.Label("Teleport all to: " + vents[selectedVentId]);
                selectedVentId = Mathf.RoundToInt(GUILayout.HorizontalSlider(selectedVentId, vents.Keys.First(), vents.Keys.Last()));
                if (GUILayout.Button("Teleport All Players to Vent"))
                    TeleportAllToVent();
            }

            GUI.enabled = true;
            lobbyDisableRoleIntro = GUILayout.Toggle(lobbyDisableRoleIntro, "Disable role intro");
            if (!drainEnabled) LobbyState.DisableRoleIntro = lobbyDisableRoleIntro;
            GUI.enabled = host;
            LobbyState.DisableGameEnding = GUILayout.Toggle(LobbyState.DisableGameEnding, "Disable game ending");

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Force Crewmate Victory")) ForceVictory(GameOverReason.CrewmatesByTask);
            if (GUILayout.Button("Force Impostor Victory")) ForceVictory(GameOverReason.ImpostorsByKill);
            GUILayout.EndHorizontal();

            GUILayout.Space(5);
            GUILayout.Label("Impostors next game:");
            customImpostorAmountEnabled = GUILayout.Toggle(customImpostorAmountEnabled, "Use custom impostor amount");
            if (!customImpostorAmountEnabled)
                LobbyState.RequestedImpostorCount = -1;
            DrawImpostorCountInput();
            GUI.enabled = customImpostorAmountEnabled;
            if (GUILayout.Button("Apply Impostor Amount")) ApplyImpostorAmount();
            GUI.enabled = true;
            lobbyAutoReturnLobby = GUILayout.Toggle(lobbyAutoReturnLobby, "Auto return to lobby after game ending");
            if (!drainEnabled) LobbyState.AutoReturnLobby = lobbyAutoReturnLobby;
            GUI.enabled = true;
        }

        private void ForceStartGame()
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
            AmongUsClient.Instance.StartGame();
        }

        private void CallMeeting()
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.IsGameStarted ||
                PlayerControl.LocalPlayer == null || PlayerControl.LocalPlayer.Data == null ||
                PlayerControl.LocalPlayer.Data.IsDead || MeetingHud.Instance != null)
                return;

            PlayerControl.LocalPlayer.CmdReportDeadBody(null);
        }

        private void EndMeeting()
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost || MeetingHud.Instance == null)
                return;
            try { MeetingHud.Instance.RpcClose(); }
            catch (Exception error) { PluginLog(error, "End meeting failed"); }
        }

        private void AllowAllToChatMidGame()
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost ||
                !AmongUsClient.Instance.IsGameStarted || PlayerControl.LocalPlayer == null ||
                PlayerControl.LocalPlayer.Data == null || PlayerControl.LocalPlayer.Data.IsDead ||
                MeetingHud.Instance != null)
                return;

            if (MeetingRoomManager.Instance == null || HudManager.Instance == null)
                return;

            MeetingRoomManager.Instance.AssignSelf(PlayerControl.LocalPlayer, null);
            PlayerControl.LocalPlayer.RpcStartMeeting(null);
            HudManager.Instance.OpenMeetingRoom(PlayerControl.LocalPlayer);
            StartCoroutine(CloseRealMeeting().WrapToIl2Cpp());
        }

        private IEnumerator CloseRealMeeting()
        {
            float deadline = Time.unscaledTime + 2f;
            while (MeetingHud.Instance == null && Time.unscaledTime < deadline)
                yield return null;
            if (MeetingHud.Instance != null)
            {
                try { MeetingHud.Instance.RpcClose(); }
                catch (Exception error) { PluginLog(error, "Rapid meeting close failed"); }
            }
        }

        private void KickOrBanAll(bool ban)
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost || PlayerControl.AllPlayerControls == null)
                return;

            foreach (PlayerControl player in PlayerControl.AllPlayerControls)
            {
                if (player != null && player.Data != null && player != PlayerControl.LocalPlayer && player.OwnerId != AmongUsClient.Instance.HostId)
                    AmongUsClient.Instance.KickPlayer(player.OwnerId, ban);
            }
        }

        private void SpawnSelectedMap()
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
            AmongUsClient.Instance.StartCoroutine(SpawnMapCoroutine((byte)Mathf.Clamp(selectedMapId, 0, MapNames.Length - 1)).WrapToIl2Cpp());
        }

        private IEnumerator SpawnMapCoroutine(byte mapId)
        {
            AsyncOperationHandle<GameObject> handle = AmongUsClient.Instance.ShipPrefabs[mapId].InstantiateAsync(null, false);
            yield return handle;
            if (!handle.IsValid() || handle.Result == null) yield break;

            ShipStatus ship = handle.Result.GetComponent<ShipStatus>();
            if (ship != null)
                AmongUsClient.Instance.Spawn(ship, -2, SpawnFlags.None);
        }

        private void DespawnMap()
        {
            if (ShipStatus.Instance != null && AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost)
                ShipStatus.Instance.Despawn();
        }

        private void SpawnLobby()
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
            foreach (InnerNetObject prefab in AmongUsClient.Instance.NonAddressableSpawnableObjects)
            {
                if (prefab != null && prefab.SpawnId == 2)
                {
                    LobbyBehaviour lobby = UnityEngine.Object.Instantiate(prefab).Cast<LobbyBehaviour>();
                    AmongUsClient.Instance.Spawn(lobby, -2, SpawnFlags.None);
                    return;
                }
            }
        }

        private void DespawnLobby()
        {
            if (LobbyBehaviour.Instance != null && AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost)
                LobbyBehaviour.Instance.Despawn();
        }

        private void CloseAllDoors()
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.IsGameStarted || ShipStatus.Instance == null ||
                ShipStatus.Instance.AllDoors == null)
                return;

            try
            {
                HashSet<SystemTypes> rooms = new HashSet<SystemTypes>();
                foreach (OpenableDoor door in ShipStatus.Instance.AllDoors)
                {
                    if (door != null)
                        rooms.Add(door.Room);
                }

                foreach (SystemTypes room in rooms)
                    ShipStatus.Instance.RpcCloseDoorsOfType(room);
            }
            catch (Exception error)
            {
                PluginLog(error, "Close all doors failed(KRUSH i SWEAR if this error ever pops up in the logs)");
            }
        }

        private void TeleportAllToVent()
        {
            if (ShipStatus.Instance == null || PlayerControl.AllPlayerControls == null) return;
            if (PlayerControl.LocalPlayer != null && PlayerControl.LocalPlayer.Data != null && !PlayerControl.LocalPlayer.Data.Disconnected)
            {
                PlayerControl.LocalPlayer.MyPhysics.RpcBootFromVent(selectedVentId);
                MovePlayerToVentLocally(PlayerControl.LocalPlayer, selectedVentId);
            }
            foreach (PlayerControl player in PlayerControl.AllPlayerControls)
            {
                if (player != null && player != PlayerControl.LocalPlayer && player.Data != null && !player.Data.Disconnected)
                    player.MyPhysics.RpcBootFromVent(selectedVentId);
            }
        }

        private static void MovePlayerToVentLocally(PlayerControl player, int ventId)
        {
            if (player == null || ShipStatus.Instance == null || ShipStatus.Instance.AllVents == null)
                return;
            foreach (Vent vent in ShipStatus.Instance.AllVents)
            {
                if (vent != null && vent.Id == ventId)
                {
                    player.transform.position = vent.transform.position;
                    return;
                }
            }
        }

        private void ForceVictory(GameOverReason reason)
        {
            if (GameManager.Instance == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
            LobbyState.DisableGameEnding = false;
            GameManager.Instance.RpcEndGame(reason, false);
        }

        private void ApplyImpostorAmount()
        {
            int count;
            if (!int.TryParse(impostorCountInput, out count)) count = 1;
            count = Mathf.Clamp(count, 0, 15);
            impostorCountInput = count.ToString();
            LobbyState.ImpostorCount = count;
            LobbyState.RequestedImpostorCount = customImpostorAmountEnabled ? count : -1;
        }

        private static int StepNumber(string value, int min, int max, int[] steps)
        {
            int.TryParse(value, out int number);
            GUILayout.BeginHorizontal();
            GUILayout.Label(number.ToString(), GUILayout.Width(60f));
            foreach (int step in steps)
                if (GUILayout.Button(step > 0 ? "+" + step : step.ToString(), GUILayout.Width(45f), GUILayout.Height(30f)))
                    number += step;
            GUILayout.EndHorizontal();
            return Math.Clamp(number, min, max);
        }

        private void DrawImpostorCountInput()
        {
            if (OperatingSystem.IsAndroid())
            {
                impostorCountInput = StepNumber(impostorCountInput, 0, 15, new[] { -1, 1 }).ToString();
                return;
            }

            Rect rect = GUILayoutUtility.GetRect(120f, 24f, GUILayout.Width(120f), GUILayout.Height(24f));
            GUI.Box(rect, string.Empty);
            GUI.Label(new Rect(rect.x + 6f, rect.y + 3f, rect.width - 12f, rect.height - 6f), impostorCountInput);
            Event current = Event.current;
            if (current == null) return;
            if (current.type == EventType.MouseDown)
            {
                impostorInputFocused = rect.Contains(current.mousePosition);
                if (impostorInputFocused) impostorInputReplaceOnType = true;
                if (impostorInputFocused) current.Use();
                return;
            }
            if (current.type != EventType.KeyDown || !impostorInputFocused) return;
            if (current.keyCode == KeyCode.Backspace)
            {
                if (impostorCountInput.Length > 0) impostorCountInput = impostorCountInput.Substring(0, impostorCountInput.Length - 1);
                current.Use();
                return;
            }
            if (current.keyCode >= KeyCode.Alpha0 && current.keyCode <= KeyCode.Alpha9)
            {
                char digit = (char)('0' + (current.keyCode - KeyCode.Alpha0));
                if (impostorInputReplaceOnType || impostorCountInput.Length >= 2)
                {
                    impostorCountInput = digit.ToString();
                    impostorInputReplaceOnType = false;
                }
                else
                {
                    impostorCountInput += digit;
                }
                current.Use();
            }
        }

        private void DrawDrainCycleInput()
        {
            if (OperatingSystem.IsAndroid())
            {
                drainCycleInput = StepNumber(drainCycleInput, 1, 999999, new[] { -10, -1, 1, 10 }).ToString();
                return;
            }

            Rect rect = GUILayoutUtility.GetRect(120f, 24f, GUILayout.Width(120f), GUILayout.Height(24f));
            GUI.Box(rect, string.Empty);
            GUI.Label(new Rect(rect.x + 6f, rect.y + 3f, rect.width - 12f, rect.height - 6f), drainCycleInput);

            Event current = Event.current;
            if (current == null)
                return;

            if (current.type == EventType.MouseDown)
            {
                drainInputFocused = rect.Contains(current.mousePosition);
                if (drainInputFocused)
                    current.Use();
                return;
            }

            if (current.type != EventType.KeyDown || !drainInputFocused)
                return;

            if (current.keyCode == KeyCode.Backspace)
            {
                if (!string.IsNullOrEmpty(drainCycleInput))
                    drainCycleInput = drainCycleInput.Substring(0, drainCycleInput.Length - 1);
                current.Use();
            }
            else if (char.IsDigit(current.character) && drainCycleInput.Length < 6)
            {
                drainCycleInput += current.character;
                current.Use();
            }
        }

        private void SelectAllCrewmates()
        {
            selectedPlayers.Clear();
            if (PlayerControl.AllPlayerControls == null) return;
            for (int i = 0; i < PlayerControl.AllPlayerControls.Count; i++)
            {
                PlayerControl player = PlayerControl.AllPlayerControls[i];
                if (player == null || player.Data == null) continue;
                if (AntiNukeState.IgnoreGhosts && player.Data.IsDead) continue;
                if (AntiNukeState.IgnoreImpostors && player.Data.Role != null && player.Data.Role.IsImpostor) continue;
                selectedPlayers.Add(player.PlayerId);
            }
            protectionTimer = 0f;
            lastActivePlayerCount = -1;
        }

        private void ProtectSelectedPlayers()
        {
            PlayerControl local = PlayerControl.LocalPlayer;
            if (local == null || PlayerControl.AllPlayerControls == null || PlayerControl.AllPlayerControls.Count == 0) return;
            for (int i = 0; i < PlayerControl.AllPlayerControls.Count; i++)
            {
                PlayerControl target = PlayerControl.AllPlayerControls[i];
                if (target == null || target.Data == null || !selectedPlayers.Contains(target.PlayerId)) continue;
                if (AntiNukeState.IgnoreGhosts && target.Data.IsDead) continue;
                if (AntiNukeState.IgnoreImpostors && target.Data.Role != null && target.Data.Role.IsImpostor) continue;

                byte colorId = 0;
                if (target.Data.DefaultOutfit != null) colorId = (byte)target.Data.DefaultOutfit.ColorId;
                local.RpcProtectPlayer(target, colorId);
            }
        }
    }
}

// Its finally done🐛
