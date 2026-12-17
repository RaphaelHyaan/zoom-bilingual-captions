"""Rebuild the unpacked Windows app. No credentials are used during the build."""
import argparse
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
from urllib.request import urlopen
import zipfile

ROOT = Path(__file__).resolve().parent
SRC = ROOT / 'src'
RELEASES = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/'
ASR = 'sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-480ms-int8'
PUNCT = 'sherpa-onnx-online-punct-en-2024-08-06'
MT = 'translate-en_zh-1_9'
VAD = 'silero_vad_v5.onnx'


def download(cache, name, url, digest):
    cache.mkdir(parents=True, exist_ok=True)
    dest = cache / name
    if not dest.exists():
        tmp = dest.with_suffix('.part')
        print('Fetching', name, flush=True)
        with urlopen(url, timeout=120) as reply, tmp.open('wb') as output:
            shutil.copyfileobj(reply, output)
        if hashlib.sha256(tmp.read_bytes()).hexdigest() != digest.lower():
            raise ValueError('Download checksum mismatch: ' + name)
        tmp.replace(dest)
    with dest.open('rb') as f:
        if hashlib.file_digest(f, 'sha256').hexdigest() != digest.lower():
            raise ValueError('Cached file checksum mismatch: ' + name)
    return dest


def install_models(cache, models):
    models.mkdir(parents=True, exist_ok=True)
    vad = download(cache, VAD, RELEASES + 'asr-models/' + VAD,
                   '6B99CBFD39246B6706F98EC13C7C50C6B299181F2474FA05CBC8046ACC274396')
    shutil.copyfile(vad, models / VAD)
    sources = [
        ('asr.tar.bz2', RELEASES + 'asr-models/' + ASR + '.tar.bz2',
         'DA93061CBF7B708B6B65976F70B29F519BE29DF750D8CDCABF98C65645930F13',
         ASR, ['tokens.txt', 'encoder.int8.onnx', 'decoder.int8.onnx', 'joiner.int8.onnx']),
        ('punct.tar.bz2', RELEASES + 'punctuation-models/' + PUNCT + '.tar.bz2',
         '9F5E5A72C7D2829635BD074FCE92B6BBD5B78DA8A52E7AD8ED1BE933F366B99D',
         PUNCT, ['model.int8.onnx', 'bpe.vocab', 'README.md'])
    ]
    for name, url, checksum, subdir, files in sources:
        src = download(cache, name, url, checksum)
        print('Unpacking', subdir, flush=True)
        (models / subdir).mkdir(exist_ok=True)
        wanted = {subdir + '/' + file for file in files}
        with tarfile.open(src, mode='r|bz2') as tar:
            for item in tar:
                rel = item.name.removeprefix('./')
                if item.isfile() and rel in wanted:
                    with tar.extractfile(item) as f, (models / rel).open('wb') as dst:
                        shutil.copyfileobj(f, dst)
                    wanted.remove(rel)
        if wanted:
            raise ValueError('Missing model files: ' + str(wanted))
    package = download(cache, 'en_zh.zip', 'https://argos-net.com/v1/' + MT + '.argosmodel',
                       '433E7C4F034D87FBE2353161E05F18646D7999452F801A4E1F0378522B9850AB')
    (models / MT / 'model').mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(package) as z:
        for part in ('README.md', 'metadata.json', 'sentencepiece.model', 'model/config.json',
                     'model/model.bin', 'model/shared_vocabulary.json'):
            (models / MT / part).write_bytes(z.read(MT + '/' + part))


def compile_app(output, data):
    fx = Path(os.environ['WINDIR']) / 'Microsoft.NET' / 'Framework64' / 'v4.0.30319'
    csc = [fx / 'csc.exe', '/nologo', '/platform:x64', '/optimize+', '/codepage:65001']
    refs = [fx / 'WPF' / (lib + '.dll') for lib in ('PresentationCore', 'PresentationFramework', 'WindowsBase')]
    refs.extend([fx / 'System.Xaml.dll', fx / 'System.Security.dll'])
    subprocess.run(csc + ['/out:' + str(data / 'ZoomAudio.exe'), SRC / 'ZoomAudio.cs'], check=True)
    subprocess.run(csc + ['/target:winexe', '/out:' + str(output / 'Zoom 英中字幕.exe'),
                         '/win32icon:' + str(SRC / 'caption.ico')] +
                   ['/r:' + str(ref) for ref in refs] +
                   [SRC / f for f in ('CaptionWindow.cs', 'CaptionHistory.cs', 'Preferences.cs')], check=True)
    for f in ('window.xaml', 'settings.xaml', 'caption.py', 'cloud.py', 'live.py'):
        shutil.copyfile(SRC / f, data / f)
    (data / 'python.path').write_text(sys.executable, encoding='utf-8')
    synth = subprocess.run(['powershell.exe', '-NoProfile', '-NonInteractive', '-Command',
                            (SRC / 'demo.ps1').read_text(encoding='utf-8')], cwd=data)
    if synth.returncode:
        print('Could not generate the optional demo. Install an English Windows voice to enable it.')


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--cache', type=Path, default=ROOT / '.cache')
    parser.add_argument('--output', type=Path, default=ROOT / 'dist')
    parser.add_argument('--wheels', type=Path, help='Use an offline wheel directory')
    args = parser.parse_args()
    if sys.platform != 'win32' or sys.maxsize < 2**32 or sys.version_info[:2] != (3, 12):
        raise SystemExit('Use 64-bit Python 3.12 on Windows.')
    output = args.output.resolve()
    data = output / 'ZoomCaption'
    data.mkdir(parents=True, exist_ok=True)
    compile_app(output, data)
    pip = [sys.executable, '-I', '-m', 'pip', 'install', '--disable-pip-version-check',
           '--only-binary=:all:', '--no-compile', '--upgrade', '--target', data / 'lib',
           '-r', ROOT / 'requirements.txt']
    if args.wheels:
        pip.extend(['--no-index', '--find-links', args.wheels.resolve()])
    subprocess.run(pip, check=True)
    install_models(args.cache.resolve(), data / 'models')
    print('Ready:', output / 'Zoom 英中字幕.exe')


if __name__ == '__main__':
    main()
