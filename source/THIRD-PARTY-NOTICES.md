# RayDisk 睿存第三方告知

本文件保留第三方许可。下列 MIT 许可仅适用于相应的 MicroKit 材料。RayDisk 项目代码、品牌和图标的权利状态另见 [RIGHTS.md](RIGHTS.md)。

## MicroKit UI

[MicroKit 项目](https://github.com/henriquegpb/microkit) · Henrique Barone

家族界面资料记载曾参考计数、标签切换、卡片悬停与按钮边缘光效。此包中的 shared/Theme.cs 标注了 Cursor Edge Glow 的交互参考，采用 Windows Forms 与 GDI+ 绘制。当前包不含 MicroKit 的 React 运行环境。

为保留可能适用的告知，在此附上核验时的完整许可文本。[上游 LICENSE 快照](https://github.com/henriquegpb/microkit/blob/eda6844bc0d6ed1ea3de9c094c7bfe3973492881/LICENSE) 用于核对署名和许可原文。历史实现实际参考的提交及代码复用范围仍待确认，未认定该快照为实际采用版本。

```text
MIT License

Copyright (c) 2026 Henrique Barone

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## 系统组件与外部工具

程序调用由 Windows 提供的设备管理、WMI、存储接口、Restart Manager 和桌面组件，按名称使用系统字体，依赖用户环境中的 .NET Framework。上述系统组件及字体文件均未随包分发。

说明或诊断中提及的 CrystalDiskInfo 和 HWiNFO 由各自项目独立提供。此包未附带这些工具。睿序的设备导入和睿港的窗口跳转属于可选联动，不包含其他产品的程序、账户或个人配置。
