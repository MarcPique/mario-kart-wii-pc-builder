import unittest,tempfile,zipfile,sys,struct,argparse,os,json,hashlib
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/'worker'))
import build_game
from prepare_original_ui import pack,read

class BuilderTests(unittest.TestCase):
    def test_retired_multisession_sources_removed_without_touching_user_data(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);work=root/'work';payload=root/'payload';(payload/'patches').mkdir(parents=True)
            workspace=work/'Install/BuildWorkspace';old=workspace/'runtime/src/pc_local_sessions.cpp';old.parent.mkdir(parents=True);old.write_text('retired')
            keep=workspace/'runtime/src/hle.cpp';keep.write_text('upstream')
            save=work/'UserData/Saves/slot.dat';save.parent.mkdir(parents=True);save.write_bytes(b'own save')
            build_game.apply_sources(work,payload)
            self.assertFalse(old.exists());self.assertEqual(keep.read_text(),'upstream');self.assertEqual(save.read_bytes(),b'own save')

    def test_source_update_invalidates_newer_cached_object_only_on_content_change(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);payload=root/'payload';source=payload/'patches/runtime/src/example.cpp';source.parent.mkdir(parents=True)
            work=root/'work';target=work/'Install/BuildWorkspace/runtime/src/example.cpp';target.parent.mkdir(parents=True)
            source.write_text('replacement');target.write_text('old source')
            os.utime(source,(1000,1000));os.utime(target,(2000,2000))
            build_game.apply_sources(work,payload)
            self.assertEqual(target.read_text(),'replacement')
            self.assertGreater(target.stat().st_mtime,2000)
            timestamp=target.stat().st_mtime_ns
            build_game.apply_sources(work,payload)
            self.assertEqual(target.stat().st_mtime_ns,timestamp)

    def test_retro_pack_cache_refreshes_when_archive_pin_changes(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);work=root/'work';work.mkdir();(work/'.mkwii-builder-workspace').touch()
            old=work/'RetroRewind6/Binaries';old.mkdir(parents=True);(old/'Code.pul').write_bytes(b'old code')
            marker=work/'retro-ready.json';marker.write_text(json.dumps({'sha256':'old-archive'}))
            code=b'new 6.14.3 code';xml=b'new 6.14.3 XML';archive=root/'retro.zip'
            with zipfile.ZipFile(archive,'w',zipfile.ZIP_DEFLATED) as z:
                z.writestr('RetroRewind6/Binaries/Code.pul',code)
                z.writestr('RetroRewind6/xml/RetroRewind6.xml',xml)
            pin={'version':'6.14.3','sha256':'new-archive','maximum_expanded_bytes':1024,
                 'code_pul':{'path':'Binaries/Code.pul','bytes':len(code),'sha256':hashlib.sha256(code).hexdigest()},
                 'riivolution_xml':{'path':'xml/RetroRewind6.xml','bytes':len(xml),'sha256':hashlib.sha256(xml).hexdigest()}}
            result=build_game.prepare_retro(archive,work,pin)
            self.assertEqual((result/'Binaries/Code.pul').read_bytes(),code)
            self.assertEqual((result/'xml/RetroRewind6.xml').read_bytes(),xml)
            self.assertEqual(json.loads(marker.read_text())['sha256'],'new-archive')

    def test_retro_pack_bad_code_hash_preserves_previous_cache(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);work=root/'work';work.mkdir();(work/'.mkwii-builder-workspace').touch()
            old=work/'RetroRewind6/Binaries';old.mkdir(parents=True);(old/'Code.pul').write_bytes(b'old code')
            marker=work/'retro-ready.json';marker.write_text(json.dumps({'sha256':'old-archive'}))
            code=b'bad code';xml=b'new XML';archive=root/'retro.zip'
            with zipfile.ZipFile(archive,'w',zipfile.ZIP_DEFLATED) as z:
                z.writestr('RetroRewind6/Binaries/Code.pul',code)
                z.writestr('RetroRewind6/xml/RetroRewind6.xml',xml)
            pin={'version':'6.14.3','sha256':'new-archive','maximum_expanded_bytes':1024,
                 'code_pul':{'path':'Binaries/Code.pul','bytes':len(code),'sha256':'0'*64},
                 'riivolution_xml':{'path':'xml/RetroRewind6.xml','bytes':len(xml),'sha256':hashlib.sha256(xml).hexdigest()}}
            with self.assertRaisesRegex(ValueError,'SHA256 no coincide'):
                build_game.prepare_retro(archive,work,pin)
            self.assertEqual((work/'RetroRewind6/Binaries/Code.pul').read_bytes(),b'old code')
    def test_archive_round_trip(self):
        with tempfile.TemporaryDirectory() as folder:
            path=Path(folder)/'example.szs';files={'bg/ctrl/test.brctr':b'local mock resource','message/own.txt':'Español'.encode()}
            path.write_bytes(pack(files));self.assertEqual(read(path),files)

    def test_reject_zip_traversal_and_symlinks(self):
        for name in ['../outside','/absolute','C:/outside','safe/../../outside']:
            with self.subTest(name=name),tempfile.TemporaryDirectory() as folder:
                p=Path(folder);archive=p/'input.zip'
                with zipfile.ZipFile(archive,'w') as z:z.writestr(name,'test')
                with self.assertRaises(ValueError):build_game.safe_extract(archive,p/'output')
                self.assertFalse((p/'outside').exists())
        with tempfile.TemporaryDirectory() as folder:
            p=Path(folder);entry=zipfile.ZipInfo('link');entry.external_attr=0xa1ff<<16
            with zipfile.ZipFile(p/'input.zip','w') as z:z.writestr(entry,'../target')
            with self.assertRaises(ValueError):build_game.safe_extract(p/'input.zip',p/'output')

    def test_desktop_footer_and_existing_file(self):
        with tempfile.TemporaryDirectory() as folder:
            p=Path(folder);launcher=p/'launcher.exe';launcher.write_bytes(b'MZ-test-launcher');desktop=p/'Desktop';desktop.mkdir();existing=desktop/'Mario Kart Wii.exe';existing.write_bytes(b'keep existing')
            destination=p/'Instalación PC';new=build_game.desktop_exe(launcher,desktop,destination);data=new.read_bytes();magic,size=struct.unpack('<8sQ',data[-16:])
            self.assertEqual(existing.read_bytes(),b'keep existing');self.assertEqual(magic,b'MKWLINK1');self.assertEqual(data[-16-size:-16].decode(),str(destination.resolve()))

    def test_refuse_unowned_installation(self):
        with tempfile.TemporaryDirectory() as folder:
            p=Path(folder);iso=p/'own.iso';iso.write_bytes(b'test');dest=p/'game';(dest/'GameData').mkdir(parents=True);save=dest/'GameData/keep';save.write_bytes(b'keep')
            options=argparse.Namespace(iso=str(iso),install_dir=str(dest))
            with self.assertRaisesRegex(ValueError,'otra instalación'):build_game.main(options)
            self.assertEqual(save.read_bytes(),b'keep')

    def test_cleanup_requires_owned_workspace(self):
        with tempfile.TemporaryDirectory() as folder:
            p=Path(folder);target=p/'keep';target.mkdir()
            with self.assertRaises(ValueError):build_game.remove_owned(target,p)
            self.assertTrue(target.exists())
            (p/'.mkwii-builder-workspace').touch()
            with self.assertRaises(ValueError):build_game.remove_owned(p,p)
            build_game.remove_owned(target,p);self.assertFalse(target.exists())

    def test_download_offline_rejects_wrong_hash(self):
        with tempfile.TemporaryDirectory() as folder:
            p=Path(folder);(p/'test').write_bytes(b'bad')
            with self.assertRaises(ValueError):build_game.download({'name':'test','sha256':'0'*64},p,offline=True)


    def test_wfc_pin_has_expected_metadata(self):
        pins = json.loads((ROOT/'worker/pins.json').read_text(encoding='utf-8'))
        self.assertEqual(pins['wfc']['bytes'], 30720)
        self.assertEqual(
            pins['wfc']['sha256'],
            'd4fdce2d21c76ce7e21173d1db679b97f13a712e8f5fa326f3d2078cfb41f058'
        )

    def test_download_accepts_payload_from_empty_cache(self):
        import io
        from unittest.mock import patch

        payload = b'authenticated WFC payload test fixture'

        class Response:
            status = 200
            headers = {}

            def __init__(self):
                self.stream = io.BytesIO(payload)

            def __enter__(self):
                return self

            def __exit__(self, *args):
                self.stream.close()

            def read(self, size=-1):
                return self.stream.read(size)

        with tempfile.TemporaryDirectory() as folder:
            cache = Path(folder) / 'downloads'
            pin = {
                'name': 'payload.bin',
                'url': 'https://example.invalid/payload',
                'bytes': len(payload),
                'sha256': hashlib.sha256(payload).hexdigest()
            }

            with patch('build_game.urllib.request.urlopen',
                       return_value=Response()):
                result = build_game.download(pin, cache)

            self.assertEqual(result.read_bytes(), payload)
            self.assertFalse(result.with_suffix('.bin.part').exists())

if __name__=='__main__':unittest.main()
