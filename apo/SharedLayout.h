#pragma once
#include <stdint.h>

#define MSB_SECTION_PREFIX L"Global\\SoundMixerAPO_v3_"
#define MSB_SHARED_DIR     L"%ProgramData%\\SoundMixer\\"
#define MSB_MAGIC         0x4142534Du
#define MSB_VERSION       3u
#define MSB_CLIP_RATE     48000
#define MSB_CAPACITY      (MSB_CLIP_RATE * 4)

#pragma pack(push, 8)
struct MsbShared {
    uint32_t magic;
    uint32_t version;
    uint32_t capacity;
    uint32_t apoRate;
    volatile int64_t clipId;
    volatile int64_t written;
    volatile int64_t total;
    volatile float volume;
    uint32_t reserved;
    volatile int64_t heartbeat;
    volatile int64_t playhead;
    float data[1];
};
#pragma pack(pop)

#define MSB_HEADER_SIZE 64
#define MSB_KEY_LEN     64
#define MSB_TOTAL_SIZE  (MSB_HEADER_SIZE + (size_t)MSB_CAPACITY * 2 * sizeof(float))
