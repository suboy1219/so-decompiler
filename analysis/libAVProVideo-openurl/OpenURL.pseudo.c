/*
 * Reconstructed pseudo-code for libAVProVideo.so's OpenURL path.
 * This is not original source and is not intended to compile.
 */

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

typedef struct OH_AVPlayer OH_AVPlayer;
typedef struct NativeResourceManager NativeResourceManager;
typedef struct RawFile RawFile;

typedef struct {
    int32_t fd;
    int32_t reserved;
    int64_t offset;
    int64_t length;
} RawFileDescriptor;

typedef struct OHOSAVPlayerWrapper {
    uint8_t pad_0x00[0x98];
    uint8_t url[0x28];          /* std::string at this+0x98 */
    OH_AVPlayer *player;        /* this+0xc0 */
    RawFileDescriptor fd;       /* this+0xc8 */
} OHOSAVPlayerWrapper;

extern NativeResourceManager *g_resourceManager;

extern int32_t OH_AVPlayer_SetURLSource(OH_AVPlayer *player, const char *url);
extern int32_t OH_AVPlayer_SetFDSource(OH_AVPlayer *player, int32_t fd,
                                       int64_t offset, int64_t length);
extern RawFile *OH_ResourceManager_OpenRawFile64(
    NativeResourceManager *manager, const char *path);
extern bool OH_ResourceManager_GetRawFileDescriptor64(
    RawFile *rawFile, RawFileDescriptor *descriptor);
extern int32_t OH_LOG_Print(int32_t type, int32_t level, uint32_t domain,
                            const char *tag, const char *fmt, ...);
extern void std_string_assign(void *str, const char *url);

bool OHOSAVPlayerWrapper_OpenURL(OHOSAVPlayerWrapper *self, const char *url)
{
    const char *prefix = "jar:file://";
    size_t i;
    size_t bang;

    for (i = 0; i < 11; ++i) {
        if (url[i] == '\0' || url[i] != prefix[i])
            break;
    }

    if (i == 11) {
        RawFile *raw;
        const char *rawPath;

        bang = (size_t)-1;
        for (i = 0; url[i] != '\0'; ++i) {
            if (url[i] == '!' && url[i + 1] == '/') {
                bang = i;
                break;
            }
        }

        if (bang == (size_t)-1) {
            OH_LOG_Print(0, 6, 0, "AVProVideoLog",
                         "Url format invalid, %{public}s", url);
            return false;
        }

        rawPath = url + bang + 2;
        OH_LOG_Print(0, 3, 0, "AVProVideoLog",
                     "OpenURL RawFile: %{public}s", rawPath);

        raw = OH_ResourceManager_OpenRawFile64(g_resourceManager, rawPath);
        if (raw == NULL) {
            OH_LOG_Print(0, 6, 0, "AVProVideoLog",
                         "OpenRawFile64 failed, %{public}s", rawPath);
            return false;
        }

        if (!OH_ResourceManager_GetRawFileDescriptor64(raw, &self->fd)) {
            OH_LOG_Print(0, 6, 0, "AVProVideoLog",
                         "GetRawFileDescriptor64 failed, %{public}s", rawPath);
            return false;
        }

        if (OH_AVPlayer_SetFDSource(self->player, self->fd.fd,
                                    self->fd.offset, self->fd.length) != 0) {
            OH_LOG_Print(0, 6, 0, "AVProVideoLog",
                         "OH_AVPlayer_SetFDSource failed, %{public}s",
                         rawPath);
            return false;
        }

        std_string_assign(self->url, url);
        return true;
    }

    OH_LOG_Print(0, 3, 0, "AVProVideoLog",
                 "OpenURL URLSource: %{public}s", url);

    if (OH_AVPlayer_SetURLSource(self->player, url) == 0) {
        std_string_assign(self->url, url);
        return true;
    }

    OH_LOG_Print(0, 6, 0, "AVProVideoLog",
                 "OH_AVPlayer_SetURLSource failed, %{public}s", url);
    return false;
}

bool FT_AVPPlayerOpenURL(OHOSAVPlayerWrapper *player, const char *url,
                         const char *headers)
{
    (void)headers;
    return OHOSAVPlayerWrapper_OpenURL(player, url);
}
