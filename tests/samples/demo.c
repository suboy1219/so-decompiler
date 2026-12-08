#include <stddef.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>

int demo_add(int a, int b) { return a + b; }
int demo_mul(int a, int b) { return a * b; }

char *demo_greet(const char *name) {
    size_t n = strlen(name);
    char *out = (char *)malloc(n + 8);
    if (!out) return NULL;
    snprintf(out, n + 8, "hello %s", name);
    return out;
}

uint32_t demo_crc32(const uint8_t *data, size_t len) {
    uint32_t crc = 0xFFFFFFFFu;
    for (size_t i = 0; i < len; ++i) {
        crc ^= data[i];
        for (int j = 0; j < 8; ++j)
            crc = (crc >> 1) ^ (0xEDB88320u & (uint32_t)-(int32_t)(crc & 1));
    }
    return ~crc;
}

static int hidden_score(int v) {
    if (v < 0) return -1;
    return v * 3 + 7;
}

int demo_score(int v) { return hidden_score(v); }
