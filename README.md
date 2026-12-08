# SO Decompiler

一个面向 Windows 10/11 的 ELF `.so` 静态分析与反编译桌面工具，也可直接分析腾讯 InjectFix 的 `IFIXPKG1` 热更补丁。拖入共享库后，可以查看 ELF 结构、动态依赖、导入导出符号、节区/程序段、字符串和安全属性，按调用树查看函数关系，并调用内置 RetDec 生成 C 伪代码；拖入 IFix 补丁则可直接查看被覆盖的方法、IFix IL 和启发式伪 C#。

> 仅用于分析你拥有或已获授权的二进制文件。请遵守目标软件的许可证和当地法律。

![概览](docs/screenshot-overview.png)

![C 伪代码](docs/screenshot-code.png)

## 功能

- 原生解析 ELF32/ELF64、小端/大端文件。
- 自动识别 `IFIXPKG1` 补丁，解析补丁块、类型表、方法体、异常处理、外部方法、字段和热更映射。
- 内置 IFix 指令表，无需安装或运行 `IFix.exe`；补丁方法可直接查看反汇编 IL 和启发式伪 C#。
- 展示架构、文件类型、ABI、入口点、SHA-256、Build ID、SONAME、RUNPATH/RPATH。
- 展示 `DT_NEEDED` 动态库、导入/导出/本地符号、节区、程序段和可打印字符串。
- 按导出函数生成可折叠调用树，解析 ARM64/x86/x86-64/ARM32 的直接调用和 PLT/GOT 导入符号；调用者/被调用项可一键在树中定位并展开路径。
- 支持选中单个函数做 decode-only 反编译，绕过全量反编译遇到的不支持 SIMD 指令。
- 检查 RELRO、NX、Stack Canary、FORTIFY、PIC/PIE、TEXTREL 等属性。
- 使用 RetDec v5.0 生成 C 伪代码，并保留 `.dsm`、`.ll`、`.bc` 和 `.config.json` 中间结果。
- 支持含中文/空格的文件名和输出目录。
- 支持亮色/暗色主题切换，选择会自动保存。
- 首页保留最近成功分析的 ELF/IFix 文件记录，可一键重新打开或清空。
- 应用内“帮助”提供 GitHub 项目主页、使用说明和检测更新入口。
- 检测更新读取 GitHub 最新正式发布版，覆盖已最新、发现新版、暂无正式版和网络失败反馈。
- 所有分析都在本机离线完成，不会执行目标 `.so`，也不会上传文件。

## 直接运行

发行版路径：

```text
dist\SoDecompiler\SoDecompiler.exe
```

这是自包含的 Windows x64 程序，不需要另外安装 .NET、Java 或 RetDec。

1. 双击 `SoDecompiler.exe`。
2. 拖入 `.so` 文件或 `.patch.bytes` 补丁，或点击“选择 .so / 补丁”。
3. 查看“概览”，确认架构和依赖；右上角可切换亮色/暗色主题，或打开“帮助”查看仓库并检测更新。
4. 在“调用树”页搜索并展开导出函数；点击右侧调用者/被调用项的“定位”可跳回树中对应位置，选中函数后可点击“反编译选中函数”。
5. 点击“开始反编译”生成全量 C 伪代码。
6. 在“C 伪代码”页查看结果，或点击“打开输出目录”。

IFix 补丁不需要点击“开始反编译”：载入后会自动切到“IFix 补丁”页。

默认输出目录：

```text
%USERPROFILE%\Documents\SO Decompiler\output\<文件名>_<时间戳>\
```

同一目录下会包含：

- `<文件名>.c`：RetDec 生成的 C 伪代码。
- `<文件名>.dsm`：反汇编文本。
- `<文件名>.ll` / `.bc`：LLVM IR / bitcode。
- `<文件名>.config.json`：RetDec 配置与分析信息。

## 帮助与更新

应用右上角“帮助”提供以下入口：

- GitHub 项目主页：`https://github.com/suboy1219/so-decompiler`
- 使用说明：项目 README
- 检测更新：读取 GitHub 最新正式发布版，并显示已最新、发现新版、暂无正式版或网络失败

## 支持范围

ELF 元数据解析覆盖常见 32/64 位、大小端架构，包括 x86、x86-64、ARM32、ARM64、MIPS、PowerPC、RISC-V、LoongArch 等。

RetDec 实际生成 C 伪代码的能力以其支持范围为准：

- 32 位：x86、ARM、MIPS、PIC32、PowerPC。
- 64 位：x86-64、ARM64。

其他架构仍可查看 ELF 元数据、符号、节区和字符串，但反编译后端可能拒绝生成 C。

### IFix 补丁

使用内置 `zh-en_6.6.6 / IFix 0.0.0.0` 指令表，支持 `IFIXPKG1` 补丁包。当前覆盖：

- 补丁版本、补丁块数量、程序集名和指令表版本。
- 热更方法映射、方法体、局部变量数、栈深、异常处理表。
- 方法体中的 IFix IL，以及调用、字段、字符串、分支等常见指令。
- 每个热更方法及附加方法体的启发式伪 C#。

伪 C# 是启发式结果，补丁本身不保存返回类型和 `static`/实例信息，因此统一以 `object` 展示，不能视为可编译源码。

调用树当前覆盖：

- ARM64：`BL` / `B` 直接调用，PLT/GOT 解析。
- x86-64 / x86：`E8` / `E9` / `EB` 直接调用启发式，PLT/GOT 解析。
- ARM32：ARM 模式 `BL` / `B`；Thumb 代码暂不解析。

未命名、被剥离的本地函数无法作为调用树的根节点，指向它们的调用会计入“未解析调用目标”。

## 注意事项

- “反编译”结果是启发式 C 伪代码，不是原始源码，通常不能直接编译。
- 去除符号、高强度优化或加壳会明显降低可读性。
- RetDec 全量反编译某些 ARM64 库时可能遇到不支持的 SIMD 指令。此时切到“调用树”，选中函数后使用“反编译选中函数”只处理该区间。
- 为控制发行包体积，内置 RetDec 关闭了静态代码签名检测，因此不会自动识别所有静态链接库函数。
- 发行包未进行代码签名。首次运行时 Windows SmartScreen 可能显示提醒。
- RetDec 是独立的 C++ 进程；解析恶意构造的二进制仍可能存在第三方解析器漏洞风险。建议以普通用户权限运行，并只处理可信来源或已获授权的文件。

## 项目结构

```text
so-decompiler/
  src/SoDecompiler/              WPF 桌面程序与 ELF 解析器
  backend/retdec/                精简版 RetDec v5.0 运行时
  tests/samples/                 x86-64 / ARM64 回归样例
  scripts/build.ps1              发布构建脚本
  scripts/make_icon.py           生成应用图标
  dist/                          构建产物
```

## 从源码构建

要求：

- Windows 10/11 x64
- .NET 10 SDK

开发构建：

```powershell
dotnet build .\src\SoDecompiler\SoDecompiler.csproj -c Debug
```

发布构建并生成 ZIP：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

输出：

```text
dist\SoDecompiler\SoDecompiler.exe
dist\SO-Decompiler-v1.0.0-win-x64.zip
```

## 实现说明

- `ElfAnalyzer` 直接读取 ELF header、program header、section header、dynamic 表、动态符号表和 GNU/SysV hash 表，不依赖外部解析库。
- `IFixPatchAnalyzer` 直接解析 `IFIXPKG1` 字节流；`IFixDisassembler` 和 `IFixPseudoDecompiler` 基于内置指令表还原 IL 与伪 C#。
- IFix 指令表来自固定工具 `D:\CSG_CODE_Client\CSG_cn_cn\trunk\Project\IFixToolKit\IFix.exe`：profile `zh-en_6.6.6 / IFix 0.0.0.0`、magic `0x40AFFA0D4E67E8E5`、181 个操作码。应用只内置提取出的元数据，不运行、不修改也不分发该工具。
- `CallGraphAnalyzer` 基于函数符号、`.plt` 和 `.rela.plt` 构建直接调用图；PLT 目标若对应已定义函数会回指本地函数，只有真正外部符号才作为导入叶子。
- C++ 符号使用内置的轻量 Itanium 反修饰器显示，原始 mangled 名保留在节点提示中。
- RetDec 通过独立进程调用，标准输出与错误流实时回传界面。
- RetDec 对非 ASCII 输出路径存在兼容问题，因此程序会先在纯 ASCII 临时目录中处理，再把全部结果复制回用户选择的中文/Unicode 目录。
- 前台只读取生成结果，不会加载或执行分析目标。

## 测试

仓库内附带同一份 C 源码编译出的 x86-64 和 ARM64 ELF 样例。已验证：

- ELF 架构、依赖、节区、导入/导出符号识别。
- 无节表 ELF 的符号恢复。
- ARM64/x86-64 样例的调用树构建与 PLT 导入解析。
- 中文输入/输出路径。
- x86-64 与 ARM64 的真实 C 伪代码生成。

详见 `tests/README.md`。

## 第三方组件

- RetDec v5.0，MIT License。
- Tencent InjectFix（仅指令表元数据参考），MIT License。
- OpenSSL 1.1.1w 运行库，OpenSSL/SSLeay License。
- AvalonEdit 6.3.1.120，MIT License。
- .NET 10 Runtime，MIT License。

完整许可见 `THIRD-PARTY-NOTICES.md` 及 `backend/retdec/` 下的许可证文件。
