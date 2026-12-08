# RetDec v5.0 Runtime

该目录是 RetDec Windows 官方发行包的精简运行时，供 SO Decompiler 离线调用。

## 来源

- RetDec release: https://github.com/avast/retdec/releases/tag/v5.0
- 官方包: `RetDec-v5.0-Windows-Release.7z`
- 官方包 SHA-256: `496a2d86420115eaa21ac8ff9b202282525f0a46a28a78c983f2cca0643ab101`
- `retdec-decompiler.exe` SHA-256: `5441b6e8da5cca9fe03f1a6d9012d7c0795623e21d64075ed06cb5e03341c623`
- OpenSSL 1.1.1w 安装包: https://slproweb.com/download/Win64OpenSSL-1_1_1w.exe
- OpenSSL 安装包 SHA-256: `3fdcae7c00fd6bf20c7da32b6d22988cbf74eff1273e6dce22bd61a076381781`
- `libcrypto-1_1-x64.dll` SHA-256: `13071dc72a97cf3c84fa754714c99f3b91f3aa784393994401bec0a7869cdb51`

## 精简内容

保留：

- `bin/retdec-decompiler.exe`
- `bin/libcrypto-1_1-x64.dll`
- 默认反编译配置
- Linux / ARM / C 标准库类型信息
- 加密算法模式签名
- 许可证和变更记录

移除：

- 开发用静态库和头文件
- RetDec 测试程序
- 其他独立命令行工具
- 1 GB 静态链接代码签名库
- Windows 驱动和 PE 专用类型库

应用始终以 `--disable-static-code-detection` 调用 RetDec，因此不需要静态代码签名库。

## 许可

- `LICENSE-RetDec.txt`
- `LICENSE-OpenSSL.txt`
- `share/retdec/LICENSE-PELIB`
- `share/retdec/LICENSE-THIRD-PARTY`
