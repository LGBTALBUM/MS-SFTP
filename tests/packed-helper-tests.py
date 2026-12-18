import pathlib, tempfile, tarfile, io, json, hashlib, base64, subprocess, sys
source=pathlib.Path(__file__).resolve().parents[1]/'src'/'PackedTransfer.cs'
helper=source.read_text().split('internal const string Helper="""\n',1)[1].split('\n""";',1)[0]
def run(kind):
    with tempfile.TemporaryDirectory() as tmp:
        p=pathlib.Path(tmp); w=p/'.ms-sftp-pack-test';w.mkdir(mode=0o700); dest=p/'result'; a=w/'payload.tar'; data=b'hello world'; name='../escape' if kind=='traversal' else 'sub/file.txt'
        manifest=[dict(Name='sub',Size=-1,Hash=None),dict(Name=name,Size=len(data),Hash=hashlib.sha256(data if kind!='bad-file' else b'wrong').hexdigest())]
        with tarfile.open(a,'w',format=tarfile.PAX_FORMAT) as t:
            d=tarfile.TarInfo('data/sub');d.type=tarfile.DIRTYPE;t.addfile(d)
            for n,b in [('data/'+name,data),('manifest.json',json.dumps(manifest).encode())]:
                i=tarfile.TarInfo(n);i.size=len(b);t.addfile(i,io.BytesIO(b))
        if kind=='collision':dest.mkdir()
        digest=hashlib.sha256(a.read_bytes()).hexdigest() if kind!='bad-archive' else '0'*64
        r=subprocess.run([sys.executable,'-c',helper,*[base64.b64encode(str(x).encode()).decode() for x in (w,dest,digest)]],capture_output=True)
        if kind=='valid':assert r.returncode==0,r.stderr;assert (dest/'sub/file.txt').read_bytes()==data
        else:assert r.returncode!=0;assert not (dest/'sub').exists();assert not (p/'escape').exists()
        print('PASS packed helper:',kind)
for kind in ('valid','bad-file','bad-archive','traversal','collision'):run(kind)
helper=source.read_text().split('internal const string DownloadHelper="""\n',1)[1].split('\n""";',1)[0]
for kind in ('valid','symlink','hardlink','oversize'):
    with tempfile.TemporaryDirectory() as tmp:
        p=pathlib.Path(tmp); root=p/'source';root.mkdir();w=p/'.ms-sftp-pack-test';w.mkdir(mode=0o700);(root/'empty').mkdir();(root/'file').write_bytes(b'hello')
        if kind=='symlink':(root/'link').symlink_to(root/'file')
        if kind=='hardlink':__import__('os').link(root/'file',root/'link')
        if kind=='oversize':(root/'file').write_bytes(b'x'*1048577)
        r=subprocess.run([sys.executable,'-c',helper,*[base64.b64encode(str(x).encode()).decode() for x in (root,w)]],capture_output=True)
        if kind=='valid':
            assert r.returncode==0,r.stderr
            a=w/'payload.tar';assert a.stat().st_mode & 0o077 == 0;assert hashlib.sha256(a.read_bytes()).hexdigest()==r.stdout.decode().strip()
            with tarfile.open(a) as t:
                assert t.extractfile('data/file').read()==b'hello';assert t.getmember('data/empty').isdir();assert json.load(t.extractfile('manifest.json'))[1]['Hash']==hashlib.sha256(b'hello').hexdigest()
        else:assert r.returncode!=0
        print('PASS download helper:',kind)
