// A stand-in for Valve's steam_api, written for Geewiz's tests: the few flat functions SteamPlatform calls, kept in memory. Nothing of Valve's is in it.
#include <stdint.h>
#include <string.h>
#include <stdio.h>
#define API __attribute__((visibility("default")))
typedef struct { int32_t user, kind; uint8_t *data; int32_t size; } Message;
static int iface, unlocked[4], initialised, restart, stores;
static const char *names[4] = { "FIRST_STEPS", "COLLECTOR", "ONLY_ON_STEAM", 0 };
static char file_names[8][64]; static uint8_t files[8][65536]; static int sizes[8], file_count;
static float shells; static char dialog[64];
static Message queue[8]; static int queued, taken; static uint8_t overlay;
static struct { uint64_t call; int32_t kind; uint32_t size; } completed;
static int which(const char *n) { for (int i = 0; names[i]; i++) if (!strcmp(names[i], n)) return i; return -1; }
static int file(const char *n) { for (int i = 0; i < file_count; i++) if (!strcmp(file_names[i], n)) return i; return -1; }

API int SteamAPI_InitFlat(char *why) { initialised++; return 0; }
API void SteamAPI_Shutdown(void) { initialised = 0; }
API void SteamAPI_RunCallbacks(void) { }
API uint8_t SteamAPI_RestartAppIfNecessary(uint32_t app) { return restart && !initialised; }
API void Fake_Restart(int on) { restart = on; }
API int Fake_Initialised(void) { return initialised; }
API const char *Fake_Dialog(void) { return dialog; }
API void Fake_Overlay(int open) { overlay = open; queue[queued++] = (Message){ 1, 331, &overlay, 1 }; }
API void *SteamAPI_SteamUserStats_v013(void) { return &iface; }
API void *SteamAPI_SteamFriends_v018(void) { return &iface; }
API void *SteamAPI_SteamUser_v023(void) { return &iface; }
API void *SteamAPI_SteamUtils_v010(void) { return &iface; }
API void *SteamAPI_SteamApps_v008(void) { return &iface; }
API void *SteamAPI_SteamRemoteStorage_v016(void) { return &iface; }
API const char *SteamAPI_ISteamFriends_GetPersonaName(void *f) { return "Tester"; }
API uint64_t SteamAPI_ISteamUser_GetSteamID(void *u) { return 42; }

API uint8_t SteamAPI_ISteamUserStats_GetAchievement(void *s, const char *n, uint8_t *got) { int i = which(n); if (i < 0) return 0; *got = unlocked[i]; return 1; }
API uint8_t SteamAPI_ISteamUserStats_GetAchievementAndUnlockTime(void *s, const char *n, uint8_t *got, uint32_t *at) { int i = which(n); if (i < 0) return 0; *got = unlocked[i]; *at = unlocked[i] ? 1700000000u : 0; return 1; }
API uint8_t SteamAPI_ISteamUserStats_SetAchievement(void *s, const char *n) { int i = which(n); if (i < 0) return 0; unlocked[i] = 1; return 1; }
API uint8_t SteamAPI_ISteamUserStats_ClearAchievement(void *s, const char *n) { int i = which(n); if (i < 0) return 0; unlocked[i] = 0; return 1; }
API uint8_t SteamAPI_ISteamUserStats_ResetAllStats(void *s, uint8_t too) { memset(unlocked, 0, sizeof unlocked); shells = 0; return 1; }
API uint8_t SteamAPI_ISteamUserStats_IndicateAchievementProgress(void *s, const char *n, uint32_t a, uint32_t b) { return which(n) >= 0; }
API uint8_t SteamAPI_ISteamUserStats_StoreStats(void *s) { stores++; return 1; }
API uint32_t SteamAPI_ISteamUserStats_GetNumAchievements(void *s) { return 3; }
API const char *SteamAPI_ISteamUserStats_GetAchievementName(void *s, uint32_t i) { return names[i]; }
API uint8_t SteamAPI_ISteamUserStats_GetStatFloat(void *s, const char *n, float *v) { if (strcmp(n, "Shells")) return 0; *v = shells; return 1; }
API uint8_t SteamAPI_ISteamUserStats_GetStatInt32(void *s, const char *n, int32_t *v) { return 0; }
API uint8_t SteamAPI_ISteamUserStats_SetStatFloat(void *s, const char *n, float v) { if (strcmp(n, "Shells")) return 0; shells = v; return 1; }
API uint8_t SteamAPI_ISteamUserStats_SetStatInt32(void *s, const char *n, int32_t v) { return 0; }

// A leaderboard that isn't there: its answer arrives through the queue, as every answer does.
API uint64_t SteamAPI_ISteamUserStats_FindOrCreateLeaderboard(void *s, const char *n, int a, int b) { completed.call = 77; completed.kind = 1104; completed.size = 16; queue[queued++] = (Message){ 1, 703, (uint8_t *)&completed, 16 }; return 77; }
API uint64_t SteamAPI_ISteamUserStats_FindLeaderboard(void *s, const char *n) { return SteamAPI_ISteamUserStats_FindOrCreateLeaderboard(s, n, 0, 0); }

API uint8_t SteamAPI_ISteamRemoteStorage_IsCloudEnabledForAccount(void *s) { return 1; }
API uint8_t SteamAPI_ISteamRemoteStorage_IsCloudEnabledForApp(void *s) { return 1; }
API int32_t SteamAPI_ISteamRemoteStorage_GetFileCount(void *s) { return file_count; }
API const char *SteamAPI_ISteamRemoteStorage_GetFileNameAndSize(void *s, int i, int32_t *size) { *size = sizes[i]; return file_names[i]; }
API int32_t SteamAPI_ISteamRemoteStorage_GetFileSize(void *s, const char *n) { int i = file(n); return i < 0 ? 0 : sizes[i]; }
API int32_t SteamAPI_ISteamRemoteStorage_FileRead(void *s, const char *n, void *to, int32_t size) { int i = file(n); if (i < 0) return 0; if (size > sizes[i]) size = sizes[i]; memcpy(to, files[i], size); return size; }
API uint8_t SteamAPI_ISteamRemoteStorage_FileWrite(void *s, const char *n, const void *from, int32_t size) {
    int i = file(n); if (size > 65536) return 0;
    if (i < 0) { if (file_count == 8) return 0; i = file_count++; snprintf(file_names[i], 64, "%s", n); }
    memcpy(files[i], from, size); sizes[i] = size; return 1; }
API uint8_t SteamAPI_ISteamRemoteStorage_FileDelete(void *s, const char *n) { int i = file(n); if (i < 0) return 0; int last = --file_count; if (i != last) { strcpy(file_names[i], file_names[last]); memcpy(files[i], files[last], sizes[last]); sizes[i] = sizes[last]; } return 1; }

API uint8_t SteamAPI_ISteamUtils_IsOverlayEnabled(void *u) { return 1; }
API void SteamAPI_ISteamFriends_ActivateGameOverlay(void *f, const char *d) { snprintf(dialog, 64, "%s", d); }
API void SteamAPI_ISteamFriends_ActivateGameOverlayToStore(void *f, uint32_t app, int flag) { snprintf(dialog, 64, "store %u", app); }
API void SteamAPI_ISteamFriends_ActivateGameOverlayToWebPage(void *f, const char *url, int mode) { snprintf(dialog, 64, "%s", url); }
API uint8_t SteamAPI_ISteamApps_BIsDlcInstalled(void *a, uint32_t app) { return app == 1001; }
API const char *SteamAPI_ISteamApps_GetCurrentGameLanguage(void *a) { return "brazilian"; }

API void SteamAPI_ManualDispatch_Init(void) { }
API int32_t SteamAPI_GetHSteamPipe(void) { return 1; }
API void SteamAPI_ManualDispatch_RunFrame(int32_t pipe) { }
API uint8_t SteamAPI_ManualDispatch_GetNextCallback(int32_t pipe, Message *m) { if (taken == queued) { taken = queued = 0; return 0; } *m = queue[taken]; return 1; }
API void SteamAPI_ManualDispatch_FreeLastCallback(int32_t pipe) { taken++; }
API uint8_t SteamAPI_ManualDispatch_GetAPICallResult(int32_t pipe, uint64_t call, void *to, int size, int kind, uint8_t *failed) { memset(to, 0, size); *failed = 0; return call == 77; }
