# Regression Samples

`samples/demo.c` 是一份包含导出函数、内部函数、libc 调用、字符串和 CRC32 循环的小型 C 库。

`libdemo-x64.so` 与 `libdemo-arm64.so` 由 Zig 0.13.0 交叉编译：

```powershell
zig cc -target x86_64-linux-gnu -shared -fPIC -O2 demo.c -o libdemo-x64.so
zig cc -target aarch64-linux-gnu -shared -fPIC -O2 demo.c -o libdemo-arm64.so
```

## 已验证结果

两个样例均应满足：

- 类型：共享库 `ET_DYN`
- 架构：`x86-64` / `ARM64`
- 动态依赖：`libc.so.6`
- 导入：`malloc`、`snprintf`、`strlen`、`__gmon_start__`
- 导出：`demo_add`、`demo_mul`、`demo_greet`、`demo_crc32`、`demo_score`
- 生成 C 伪代码成功，包含 `demo_greet` 和 `demo_crc32`
- ARM64 与 x86-64 样例的调用树都能解析 `demo_greet → strlen/malloc/snprintf` 的 PLT 导入边
- 未命名静态函数（如 x86-64 样例里的 `hidden_score`）会计入未解析目标，不影响已命名函数之间的边

此外已验证：将 ELF section header 全部移除后，程序仍能通过 `PT_DYNAMIC`、`DT_HASH` 和动态字符串表恢复导入/导出符号。

## 手动验证

在应用内加载两个 `.so`，切到“调用树”检查导出函数和 PLT 导入边；再点击“开始反编译”，检查 C 输出页和输出目录中的 `.c`、`.dsm`、`.ll` 文件。

也可以选中一个函数，点击“反编译选中函数”，确认生成的是 decode-only 单函数结果。

也可以直接调用内置后端：

```powershell
.\backend\retdec\bin\retdec-decompiler.exe `
  --disable-static-code-detection --cleanup `
  --output "$env:TEMP\demo.c" `
  .\tests\samples\libdemo-x64.so
```
