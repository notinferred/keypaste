import pathlib, sys, zipfile
root = pathlib.Path(sys.argv[1])
print((root / 'product-info.json').read_text()[:260])
needles = (b'com/intellij/execution/EnvFilesOptions', b'configureEnvsFromFiles', b'ShellEnvironmentReader', b'parseEnvFile', b'envFilePaths', b'getEnvFilePaths', b'EnvFile')
shared = 'lib/intellij.platform.'
found = {}
for jar in sorted(root.rglob('*.jar')):
    rel = jar.relative_to(root).as_posix()
    if rel.startswith(shared):
        continue
    try:
        with zipfile.ZipFile(jar) as z:
            for n in z.namelist():
                if n.endswith('.class'):
                    b = z.read(n)
                    k = [x.decode().split('/')[-1] for x in needles if x in b]
                    if k:
                        found[f'{rel} {n}'] = k
    except zipfile.BadZipFile:
        continue
print('== classes outside the shared platform that name an environment file or script, ', len(found))
for k, v in found.items():
    print('  ', k, v)
