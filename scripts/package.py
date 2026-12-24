"""Create source ZIP from a specific committed tree, plus optional Windows binary ZIP."""
import argparse, hashlib, io, pathlib, subprocess, zipfile
p=argparse.ArgumentParser()
p.add_argument("--binary")
args=p.parse_args()
root=pathlib.Path(__file__).resolve().parents[1]
dist=root/"dist"
dist.mkdir(exist_ok=True)
def digest(data): return hashlib.sha256(data).hexdigest()
commit=subprocess.check_output(["git","rev-parse","HEAD"],cwd=root,text=True).strip()
archive=subprocess.check_output(["git","archive","--format=zip",commit],cwd=root)
source=dist/"DevDX_v0.1.0_COMPLETE_SOURCE.zip"
with zipfile.ZipFile(io.BytesIO(archive)) as original, zipfile.ZipFile(source,"w",zipfile.ZIP_DEFLATED) as target:
    names=[n for n in original.namelist() if not n.endswith("/")]
    manifest=[]
    for n in sorted(names):
        data=original.read(n)
        target.writestr(n,data)
        manifest.append(digest(data)+"  "+n)
    target.writestr("SOURCE_MANIFEST.sha256","\n".join(manifest)+"\n")
    target.writestr("SOURCE_TREE.txt","\n".join(sorted(names))+"\n")
    target.writestr("SOURCE_COMMIT.txt",commit+"\n")
with zipfile.ZipFile(source) as z:
    assert z.testzip() is None
    for line in z.read("SOURCE_MANIFEST.sha256").decode().splitlines():
        h,n=line.split("  ",1)
        assert digest(z.read(n))==h
outputs=[source]
if args.binary:
    folder=pathlib.Path(args.binary).resolve()
    assert (folder/"DevDX.exe").is_file()
    binary=dist/"DevDX_v0.1.0_Windows_x64.zip"
    with zipfile.ZipFile(binary,"w",zipfile.ZIP_DEFLATED) as z:
        for f in sorted(folder.rglob("*")):
            if f.is_file():z.write(f,f.relative_to(folder).as_posix())
    with zipfile.ZipFile(binary) as z: assert z.testzip() is None
    outputs.append(binary)
(dist/"SHA256SUMS.txt").write_text("".join(digest(f.read_bytes())+"  "+f.name+"\n" for f in outputs),encoding="ascii")
print("Packaged",commit,*[x.name for x in outputs])
