"""把发布文件夹做成便携版 zip。

  python installer/make_portable.py <发布文件夹> <输出的 zip>
zip 中加入 portable.flag，数据就会保存在程序旁边的 Data 文件夹。只使用标准库，不改动发布文件夹。
"""
import os
import sys
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
FLAG = "portable.flag"


def main(source, target):
    if not os.path.isfile(os.path.join(source, "OmniPilot.exe")):
        sys.exit("发布文件夹中没有 OmniPilot.exe：" + source)
    if os.path.exists(os.path.join(source, "Data")):
        sys.exit("发布文件夹中有 Data，可能带有个人数据，请重新发布到空文件夹")
    os.makedirs(os.path.dirname(os.path.abspath(target)), exist_ok=True)
    count = 0
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for folder, folders, files in os.walk(source):
            folders.sort()
            for f in sorted(files):
                path = os.path.join(folder, f)
                name = os.path.relpath(path, source).replace(os.sep, "/")
                if name in (FLAG, "installed.flag") or name.endswith(".pdb"):
                    continue
                z.write(path, name)
                count += 1
        z.write(os.path.join(HERE, FLAG), FLAG)
    print(f"{count + 1} 个文件，{os.path.getsize(target) / 1048576:.1f} MB：{os.path.basename(target)}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
