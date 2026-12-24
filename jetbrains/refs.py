import pathlib, sys, zipfile
root = pathlib.Path(sys.argv[1])
print((root / 'product-info.json').read_text()[:260])
for needle in (b'com/intellij/execution/EnvFilesOptions', b'configureEnvsFromFiles', b'com/intellij/execution/configuration/EnvironmentFileOptions'):
    print('== classes naming', needle.decode())
    for jar in sorted(root.rglob('*.jar')):
        try:
            with zipfile.ZipFile(jar) as z:
                hits = [n for n in z.namelist() if n.endswith('.class') and needle in z.read(n)]
        except zipfile.BadZipFile:
            continue
        for h in hits:
            print('  ', jar.relative_to(root), h)
