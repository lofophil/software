"""按实际使用的 NuGet 包生成随程序发布的许可全文 src/OmniPilot.App/obj/THIRD-PARTY-NOTICES.txt。

每次编译前运行（在代码根目录）：
  dotnet restore OmniPilot.sln
  dotnet restore src/OmniPilot.App -r win-x64 -p:PublishReadyToRun=true
  python installer/make_notices.py
增加或更新包以后加 --list，同时更新 THIRD_PARTY_NOTICES.md（清单）。
许可原文取自各个包，一字不改；遇到没有见过的许可就报错，需要人核对后再加入。
"""
import glob
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ASSETS = os.path.join(HERE, "..", "src", "OmniPilot.App", "obj", "project.assets.json")
TESTS = os.path.join(HERE, "..", "tests", "OmniPilot.App.Tests", "obj", "project.assets.json")
# 包中只写了许可的网址，人工核对过
KNOWN = {"xunit.abstractions/2.0.3": "Apache-2.0"}
RUNTIMES = ["microsoft.netcore.app.runtime.win-x64", "microsoft.windowsdesktop.app.runtime.win-x64"]
RULE = "=" * 78

BSD2 = """Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice, this
   list of conditions and the following disclaimer in the documentation and/or
   other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS
OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN
IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE."""


def read(path):
    with open(path, encoding="utf-8-sig", errors="replace") as f:
        return f.read().replace("\r\n", "\n").strip()


def pick(folder, *names):
    """包中的许可或声明文件，文件名不分大小写。"""
    for f in os.listdir(folder):
        if f.lower() in names:
            return read(os.path.join(folder, f))
    return None


def meta(folder):
    spec = read(glob.glob(os.path.join(folder, "*.nuspec"))[0])
    get = lambda tag: (re.search(rf"<{tag}[^>]*>([^<]*)</{tag}>", spec) or [None, ""])[1].strip()
    kind = re.search(r'<license type="(\w+)"', spec)
    return dict(copyright=get("copyright") or get("authors"), url=get("projectUrl"), license=get("license"), is_file=bool(kind and kind[1] == "file"))


def main():
    with open(ASSETS, encoding="utf-8") as f:
        assets = json.load(f)
    root = next(iter(assets["packageFolders"]))
    packages = {}
    for libs in assets["targets"].values():
        for name, lib in libs.items():
            if lib.get("type") == "package":
                packages[name] = os.path.join(root, assets["libraries"][name]["path"])

    version = next(iter(assets["project"]["frameworks"].values())).get("downloadDependencies", [])
    wanted = {d["name"].lower(): re.search(r"[\d.]+", d["version"])[0] for d in version}
    runtime = os.path.join(root, RUNTIMES[0], wanted[RUNTIMES[0]])
    mit = read(os.path.join(HERE, "LICENSE.txt")).split("\n\n", 2)[2]  # 标题和版权行之后的正文

    out = ["OmniPilot 使用的第三方组件和许可", "Third-party components used by OmniPilot", "",
           "OmniPilot 本身使用 MIT 许可，见 LICENSE.txt。下列组件归各自的作者所有。",
           "OmniPilot itself is released under the MIT License, see LICENSE.txt. The components below belong to their authors.", ""]
    body, shared, notices = [], {}, {}
    for name, folder in sorted(packages.items(), key=lambda p: p[0].lower()):
        m = meta(folder)
        text = pick(folder, "license.txt", "license")
        if m["is_file"] or text:
            assert text, name + " 没有许可文件"
            label = "MIT" if "Permission is hereby granted, free of charge" in text else "BSD-3-Clause" if "Redistribution and use in source" in text else sys.exit("请核对许可：" + name)
        elif m["license"] in ("MIT", "Apache-2.0", "BSD-2-Clause"):
            label, text = m["license"], None
            shared[label] = True
        else:
            sys.exit(f"请核对许可：{name} {m['license']}")
        out.append(f"  {name.replace('/', ' ')}  ({label})")
        entry = [RULE, name.replace("/", " "), m["url"], "", ]
        entry += [text] if text else [m["copyright"], f"License: {label}（全文见后面 / full text below）"]
        body.append("\n".join(e for e in entry if e is not None))
        extra = pick(folder, "third-party-notices.txt", "notice.txt")
        if extra:
            notices.setdefault(extra, []).append(name.replace("/", " "))

    out.append(f"  .NET Runtime 和 Windows Desktop Runtime {wanted[RUNTIMES[0]]}  (MIT)")
    body.append("\n".join([RULE, f".NET Runtime {wanted[RUNTIMES[0]]}", "https://github.com/dotnet/runtime", "", pick(runtime, "license.txt")]))
    desktop = os.path.join(root, RUNTIMES[1], wanted[RUNTIMES[1]])
    body.append("\n".join([RULE, f".NET Windows Desktop Runtime {wanted[RUNTIMES[1]]}", "https://github.com/dotnet/windowsdesktop", "", pick(desktop, "license", "license.txt")]))
    runtime_notices = pick(runtime, "third-party-notices.txt")
    notices.setdefault(runtime_notices, []).append(".NET Runtime")

    apache = next(re.search(r"^ +Apache License\n +Version 2\.0, January 2004.*?END OF TERMS AND CONDITIONS", n, re.S | re.M) for n in notices if "END OF TERMS AND CONDITIONS" in n)[0]
    texts = {"MIT": "The MIT License (MIT)\n\n" + mit, "Apache-2.0": apache, "BSD-2-Clause": BSD2}
    for label in sorted(shared):
        body.append("\n".join([RULE, f"{label} 全文 / full text", "", texts[label]]))
    for text, names in notices.items():
        body.append("\n".join([RULE, "以下组件附带的声明 / Notices shipped with: " + "、".join(names), "", text]))

    target = os.path.join(os.path.dirname(ASSETS), "THIRD-PARTY-NOTICES.txt")
    with open(target, "w", encoding="utf-8-sig", newline="\r\n") as f:
        f.write("\n".join(out) + "\n\n" + "\n\n".join(body) + "\n")
    print(f"{len(packages)} 个包，{len(notices)} 份附带声明，{os.path.getsize(target)} 字节")

    # 源代码根目录中的清单，另外列出只在编译和测试时使用的包
    rows = [re.match(r"  (.+?) ([\d.]+)  \((.+)\)$", line).groups() for line in out if re.match(r"  .+ [\d.]+  \(", line)]
    md = ["# 第三方组件 / Third-party notices", "",
          "OmniPilot 的源代码不包含下列组件，编译时从 nuget.org 下载。许可全文和各组件附带的声明由 `installer/make_notices.py` 从这些包中原样取出，写成 `THIRD-PARTY-NOTICES.txt`，随程序一起安装，也可以在“设置 > 关于”中打开。", "",
          "The source code does not include these components; they are downloaded from nuget.org when building. `installer/make_notices.py` copies their full license texts and notices unchanged from the packages into `THIRD-PARTY-NOTICES.txt`, which is installed with the program and can be opened from Settings > About.", "",
          "## 随程序发布 / Shipped with the program", "", "| 名称 / Name | 版本 / Version | 许可 / License |", "|---|---|---|"]
    md += [f"| {n} | {v} | {l} |" for n, v, l in rows]
    md += ["", "## 只用于测试 / Used only by the tests", "", "| 名称 / Name | 版本 / Version | 许可 / License |", "|---|---|---|"]
    with open(TESTS, encoding="utf-8") as f:
        tests = json.load(f)
    extra = {n: os.path.join(root, tests["libraries"][n]["path"]) for libs in tests["targets"].values() for n, lib in libs.items() if lib.get("type") == "package" and n not in packages}
    for name, folder in sorted(extra.items(), key=lambda p: p[0].lower()):
        label = meta(folder)["license"] or KNOWN.get(name) or sys.exit("请核对许可：" + name)
        md.append("| {} | {} | {} |".format(*name.split("/"), label))
    table, text = os.path.join(HERE, "..", "THIRD_PARTY_NOTICES.md"), "\n".join(md) + "\n"
    if "--list" in sys.argv[1:]:
        with open(table, "w", encoding="utf-8", newline="\n") as f:
            f.write(text)
    elif read(table) != text.strip():
        sys.exit("THIRD_PARTY_NOTICES.md 和实际使用的包不一致，请加 --list 重新运行")
    print(f"THIRD_PARTY_NOTICES.md：发布 {len(rows)} 项，测试 {len(extra)} 项")


if __name__ == "__main__":
    main()
