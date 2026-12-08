# libAVProVideo.so 的 OpenURL 调用链分析

## 1. 结论

- `FT_AVPPlayerOpenURL` 位于 `0xadfc`，只有 4 字节：`b 0x13b50`。
  它不是空函数，而是编译器做的尾调用优化：直接跳到 PLT 中的
  `OHOSAVPlayerWrapper::OpenURL(char const*)`。
- 实际实现 `OHOSAVPlayerWrapper::OpenURL(char const*)` 位于 `0xae00`，
  大小 `0x4a4`，结束于 `0xb2a4`。
- 这个函数只有两条打开媒体的路径：
  1. URL 不以 `jar:file://` 开头：
     `OH_AVPlayer_SetURLSource(player, url)`，调用点 `0xafd0`。
  2. URL 以 `jar:file://` 开头：
     查找 `!/`，取 `!/` 后面的路径，依次调用
     `OH_ResourceManager_OpenRawFile64`（`0xb0ec`）→
     `OH_ResourceManager_GetRawFileDescriptor64`（`0xb0f8`）→
     `OH_AVPlayer_SetFDSource`（`0xb10c`）。
- 成功时把完整 URL 赋给 `this + 0x98` 的 `std::string`，返回 `true`；
  失败时打 hilog 并返回 `false`。
- C# 侧虽然传了 `headers`，但 native 的 4 字节 thunk 只转发了 `player` 和
  `url`，`headers`（x2）在 `OpenURL` 中没有被使用。

## 2. 样本信息

| 项目 | 值 |
|---|---|
| 文件 | `D:\P6H5_cn_cn\branches\app_hmos_trunk\P6H5\Assets\NuGetPackages\GameFriend_AVProVideo\Runtime\Plugins\OHOS\libAVProVideo.so` |
| 大小 | 82,704 字节 |
| 架构 | ELF64 / AArch64 / little-endian / `ET_DYN` |
| SONAME | `libAVProVideo.so` |
| Build ID | `d1560b5de953347b85268432266149d8c2c6d270` |
| SHA-256 | `96F0F67FE942C90E5AA63814B81C6DF625764A981569DEF6C0BA9F0A1DBCB8E1` |
| 关键依赖 | `libavplayer.so`、`librawfile.z.so`、`libhilog_ndk.z.so`、`libc++_shared.so` |

这个库的 `.dynsym` 没有被剥离，目标符号都能直接按名字找到，不需要靠字符串或
特征码猜函数。

## 3. 从 Unity C# 到 native

调用入口在：

- `D:\P6H5_cn_cn\branches\app_hmos_trunk\P6H5\Assets\NuGetPackages\GameFriend_AVProVideo\Runtime\Scripts\Internal\Players\OHOSMediaPlayer.cs:832`
- P/Invoke 声明在同一个文件的 `1118` 行：

```csharp
[DllImport(PluginName)]
[return: MarshalAs(UnmanagedType.U1)]
internal static extern bool FT_AVPPlayerOpenURL(IntPtr player, string url, string headers);
```

调用链：

```text
OHOSMediaPlayer.OpenMedia(path, headers, ...)
└─ Native.FT_AVPPlayerOpenURL(_player, path, headers)       OHOSMediaPlayer.cs:832
   └─ [libAVProVideo.so] FT_AVPPlayerOpenURL @ 0xadfc      4 字节尾跳板
      └─ PLT @ 0x13b50
         └─ OHOSAVPlayerWrapper::OpenURL(char const*) @ 0xae00
            ├─ 构造 std::string，比较前缀 "jar:file://"
            ├─ [普通 URL]
            │  ├─ OH_LOG_Print("OpenURL URLSource: %{public}s")
            │  └─ OH_AVPlayer_SetURLSource(player, url) @ 0xafd0
            └─ [jar:file:// URL]
               ├─ 搜索 "!/"，取 "!/" 之后的路径
               ├─ OH_LOG_Print("OpenURL RawFile: %{public}s")
               ├─ OH_ResourceManager_OpenRawFile64 @ 0xb0ec
               ├─ OH_ResourceManager_GetRawFileDescriptor64 @ 0xb0f8
               └─ OH_AVPlayer_SetFDSource @ 0xb10c
```

补充：C# 的 `OpenMedia` 会先把以 `/` 或 `file://` 开头的本地路径交给
`OHOSLocalMediaServer`，替换成 loopback HTTP URL。因此普通本地文件通常走
`SetURLSource`；`SetFDSource` 主要对应 `StreamingAssets` 的
`jar:file://...!/...` 路径。这是从 C# 侧代码推断出的运行时行为，不是 native
函数本身的额外分支。

## 4. 关键地址

| 符号/对象 | 地址 | 说明 |
|---|---:|---|
| `FT_AVPPlayerOpenURL` | `0xadfc` | 导出 C API，`b 0x13b50` |
| `OHOSAVPlayerWrapper::OpenURL` | `0xae00` | 实际实现，大小 `0x4a4` |
| `OH_AVPlayer_SetURLSource` PLT | `0x13ba0` | GOT `0x15798` |
| `OH_ResourceManager_OpenRawFile64` PLT | `0x13bc0` | GOT `0x157a8` |
| `OH_ResourceManager_GetRawFileDescriptor64` PLT | `0x13bd0` | GOT `0x157b0` |
| `OH_AVPlayer_SetFDSource` PLT | `0x13be0` | GOT `0x157b8` |
| `OHOSAVPlayerWrapper::OpenURL` PLT | `0x13b50` | GOT `0x15770` |
| `g_resourceManager` | `0x16c70` | `OpenRawFile64` 的第一个参数来源 |

本库内的反向引用很干净：

- `OHOSAVPlayerWrapper::OpenURL` 的内部调用者只有 `FT_AVPPlayerOpenURL` 的尾跳板。
- `OH_AVPlayer_SetURLSource` 只有 `0xafd0` 一个调用点（在 `OpenURL` 内）。
- `OH_AVPlayer_SetFDSource` 只有 `0xb10c` 一个调用点（在 `OpenURL` 内）。

同族导出 API 可以放在同一棵树里导航：

| 导出 API | 地址 | 去向 |
|---|---:|---|
| `FT_AVPPluginMakePlayer` | `0xaa10` | `operator new` → `OHOSAVPlayerWrapper` 构造函数 `0xaa68` |
| `FT_AVPPlayerOpenURL` | `0xadfc` | `OHOSAVPlayerWrapper::OpenURL` `0xae00` |
| `FT_AVPPlayerClose` | `0xb2a4` | `OHOSAVPlayerWrapper::Close` `0xb2a8` |
| `FT_AVPPlayerRelease` | `0xad0c` | `OHOSAVPlayerWrapper::~OHOSAVPlayerWrapper` `0xad38` |

`OpenURL` 内按偏移访问的成员（按本函数访问方式推断）：

| 偏移 | 用途 |
|---:|---|
| `+0x98` | 当前 URL 的 `std::string`，成功时 `assign` |
| `+0xc0` | `OH_AVPlayer*` |
| `+0xc8` | `RawFileDescriptor.fd` |
| `+0xd0` | `RawFileDescriptor.offset` |
| `+0xd8` | `RawFileDescriptor.length` |

## 5. 关键字符串

| 虚拟地址 | 字符串 | 用途 |
|---:|---|---|
| `0x5558` | `jar:file://` | 前缀判断，长度 11 |
| `0x7909` | `OpenURL URLSource: %{public}s` | 普通 URL 日志 |
| `0x60bc` | `OH_AVPlayer_SetURLSource failed, %{public}s` | URL 打开失败 |
| `0x5f1c` | `OpenURL RawFile: %{public}s` | RawFile 日志 |
| `0x58d4` | `OpenRawFile64 failed, %{public}s` | RawFile 打开失败 |
| `0x668a` | `GetRawFileDescriptor64 failed, %{public}s` | 取 FD 失败 |
| `0x731b` | `OH_AVPlayer_SetFDSource failed, %{public}s` | FD 源设置失败 |
| `0x6e6a` | `Url format invalid, %{public}s` | 没有找到 `!/` |
| `0x608f` | `AVProVideoLog` | hilog tag |

## 6. 还原后的逻辑

下面是按反汇编整理出的等价伪代码，不是原始源码：

```cpp
bool OHOSAVPlayerWrapper::OpenURL(const char* url) {
    std::string u(url);

    if (u.rfind("jar:file://", 0) == 0) {
        size_t bang = u.find('!');
        while (bang != std::string::npos) {
            if (bang + 1 < u.size() && u[bang + 1] == '/')
                break;
            bang = u.find('!', bang + 1);
        }

        if (bang == std::string::npos || bang + 1 >= u.size()) {
            OH_LOG_Print(LOG_APP, LOG_ERROR, 0, "AVProVideoLog",
                         "Url format invalid, %{public}s", url);
            return false;
        }

        std::string rawPath = u.substr(bang + 2);
        OH_LOG_Print(LOG_APP, LOG_INFO, 0, "AVProVideoLog",
                     "OpenURL RawFile: %{public}s", rawPath.c_str());

        RawFile* raw = OH_ResourceManager_OpenRawFile64(g_resourceManager,
                                                        rawPath.c_str());
        if (!raw) {
            OH_LOG_Print(LOG_APP, LOG_ERROR, 0, "AVProVideoLog",
                         "OpenRawFile64 failed, %{public}s", rawPath.c_str());
            return false;
        }

        if (!OH_ResourceManager_GetRawFileDescriptor64(raw, &this->fd)) {
            OH_LOG_Print(LOG_APP, LOG_ERROR, 0, "AVProVideoLog",
                         "GetRawFileDescriptor64 failed, %{public}s",
                         rawPath.c_str());
            return false;
        }

        if (OH_AVPlayer_SetFDSource(this->player, this->fd.fd,
                                    this->fd.offset, this->fd.length) != 0) {
            OH_LOG_Print(LOG_APP, LOG_ERROR, 0, "AVProVideoLog",
                         "OH_AVPlayer_SetFDSource failed, %{public}s",
                         rawPath.c_str());
            return false;
        }

        this->url.assign(url);
        return true;
    }

    OH_LOG_Print(LOG_APP, LOG_INFO, 0, "AVProVideoLog",
                 "OpenURL URLSource: %{public}s", url);

    if (OH_AVPlayer_SetURLSource(this->player, url) == 0) {
        this->url.assign(url);
        return true;
    }

    OH_LOG_Print(LOG_APP, LOG_ERROR, 0, "AVProVideoLog",
                 "OH_AVPlayer_SetURLSource failed, %{public}s", url);
    return false;
}
```

`FT_AVPPlayerOpenURL` 本身只是：

```cpp
bool FT_AVPPlayerOpenURL(OHOSAVPlayerWrapper* player, const char* url,
                         const char* headers) {
    (void)headers;
    return player->OpenURL(url);
}
```

## 7. 怎么方便找

### 7.1 先找符号，不要先猜函数

这个 `.so` 有完整的动态符号，直接查：

```powershell
llvm-readelf -Ws libAVProVideo.so |
  rg "FT_AVPPlayerOpenURL|OpenURL|SetURLSource|SetFDSource"
```

或者：

```powershell
llvm-nm -D --defined-only libAVProVideo.so | rg "FT_AVP|OpenURL"
```

Windows 上没有 `llvm-readelf` 时，可以用 Android NDK / HarmonyOS SDK 里的
`llvm-readelf.exe`、`llvm-nm.exe`、`llvm-objdump.exe`，也可以直接用 Ghidra
导入后按符号搜索。

### 7.2 反汇编目标区间

```powershell
llvm-objdump -d --start-address=0xadfc --stop-address=0xae10 libAVProVideo.so
llvm-objdump -d --start-address=0xae00 --stop-address=0xb2a4 libAVProVideo.so
```

`FT_AVPPlayerOpenURL` 只有 4 字节，看到 `b 0x13b50` 不要误以为函数不完整；
这是尾调用。继续跟到 `0x13b50` 的 PLT，或者直接看 `0xae00`。

### 7.3 PLT/GOT 映射

`objdump` 默认只显示 `PLT` 地址，必须把 PLT 和导入符号对应起来。不要简单按
`.rela.plt` 的序号硬套，因为本库的 PLT 头占 `0x20` 字节，第一个 PLT 项从
`0x13970` 开始；应按每个 PLT 项的 `adrp + ldr` 计算 GOT 地址，再和
`.rela.plt` 的 `r_offset` 对应。

本库已校准的映射：

```text
0x13b50 -> GOT 0x15770 -> OHOSAVPlayerWrapper::OpenURL
0x13ba0 -> GOT 0x15798 -> OH_AVPlayer_SetURLSource
0x13bc0 -> GOT 0x157a8 -> OH_ResourceManager_OpenRawFile64
0x13bd0 -> GOT 0x157b0 -> OH_ResourceManager_GetRawFileDescriptor64
0x13be0 -> GOT 0x157b8 -> OH_AVPlayer_SetFDSource
```

### 7.4 Ghidra / IDA 的操作方式

Ghidra：

1. 导入 `libAVProVideo.so`，让自动分析完成。
2. 在 Symbol Tree 中搜索 `FT_AVPPlayerOpenURL`。
3. 右键函数 → References → Show References to，确认没有其他内部调用者。
4. 跟 `b`/`BL` 到 `OHOSAVPlayerWrapper::OpenURL`。
5. 右键 → Function Graph，展开到 `SetURLSource`、`SetFDSource` 即可；
   不需要展开 STL/异常处理节点。

IDA：

1. 打开后按 `Alt+1` 打开符号窗口，搜索 `FT_AVPPlayerOpenURL`。
2. 按 `X` 看交叉引用，按 `Enter` 跟进。
3. 在函数内按 `Space` 切图形视图；对导入函数按 `Enter` 跟到 PLT/外部符号。

### 7.5 本次使用的 RetDec 命令

完整反编译这个库时，RetDec 在当前版本遇到一条 AArch64 SIMD 指令会失败：

```text
[capstone2llvmir]: Arm64: extractVectorValue(): Unknown VESS type
```

只反编译目标区间并关闭完整分析可以成功：

```powershell
retdec-decompiler.exe --silent --keep-unreachable-funcs `
  --select-decode-only --select-ranges 0xadfc-0xb2a4 `
  -o OpenURL.c libAVProVideo.so
```

机器生成的 C 输出在 `OpenURL.retdec.c`，其中参数类型和字符串符号有明显误差
（例如把立即数错误显示成 `"Player_Stop"`），所以以 `OpenURL.annotated.asm`
和本报告的伪代码为准。

## 8. 是否需要树结构

需要，但不需要“一次性递归整棵二进制”的大树。对这个 82 KB 的库，更实用的
结构是“聚焦调用树 + 全局交叉引用索引”：

1. 第一层：ELF 符号表，区分导出、内部、导入。
2. 第二层：PLT/GOT 映射，把 `BL 0x13ba0` 还原成
   `OH_AVPlayer_SetURLSource`。
3. 第三层：直接调用图，边分为普通调用 `BL`、尾调用 `B`、PLT 导入调用。
4. 第四层：以导出 API 为根的懒加载树。默认只展开 2～3 层，节点被点击时再
   展开；必须做环检测。
5. 过滤 C++ 运行时、STL、libunwind 等噪声边，否则树会被
   `std::string`、hash table、异常展开函数淹没。

最适合本需求的树就是：

```text
FT_AVPPlayerOpenURL
└─ OHOSAVPlayerWrapper::OpenURL
   ├─ OH_AVPlayer_SetURLSource
   └─ OH_ResourceManager_OpenRawFile64
      └─ OH_ResourceManager_GetRawFileDescriptor64
         └─ OH_AVPlayer_SetFDSource
```

如果要在 SoDecompiler 里做这个功能，建议增加一个“调用树”页：

- 根节点列表 = `FT_*` 导出函数。
- 节点字段：地址、mangled 名、demangled 名、大小、导出/内部/导入。
- 边字段：`BL` / `B` / PLT，以及调用点地址。
- 单击节点跳到反汇编对应地址；右键“查看反向引用”。
- 默认折叠 STL/libunwind 节点，提供过滤开关。
- 懒加载 + 环检测，避免启动时递归扫描全库。

## 9. 交付文件

- `OpenURL.annotated.asm`：`FT_AVPPlayerOpenURL` + `OpenURL` 的逐指令注释版。
- `OpenURL.pseudo.c`：人工修正后的 C++ 风格伪代码。
- `OpenURL.retdec.c`：RetDec 机器输出，仅作对照，含类型/符号误差。

