from pathlib import Path
import struct,json
from prepare_original_ui import read
ROOT=Path(__file__).resolve().parent

def bmg(data):
    assert data[:8]==b'MESGbmg1'
    sections={};p=32
    for _ in range(struct.unpack_from('>I',data,12)[0]):
        kind,size=struct.unpack_from('>4sI',data,p);assert size>=8 and p+size<=len(data)
        sections[kind]=data[p:p+size];p+=size
    info,mid,pool=sections[b'INF1'],sections[b'MID1'],sections[b'DAT1'][8:]
    count,step=struct.unpack_from('>HH',info,8);assert count==struct.unpack_from('>H',mid,8)[0] and step>=8
    offsets=[struct.unpack_from('>I',info,16+i*step)[0]&0xfffffffe for i in range(count)]
    ends=sorted(set(offsets+[len(pool)]));following={a:b for a,b in zip(ends,ends[1:])}
    result={}
    for i,start in enumerate(offsets):
        if start>=len(pool):continue
        ident=struct.unpack_from('>I',mid,16+4*i)[0];font=info[16+i*step+4]
        text=pool[start:following[start]]
        assert len(text)%2==0 and len(text)<65536
        if not text.endswith(b'\0\0'):text+=b'\0\0'
        result[ident]=(font,text)
    return result

def _u32(data, offset):
    if offset < 0 or offset + 4 > len(data):
        raise ValueError('Truncated MKWLOC04 language bank')
    return struct.unpack_from('<I', data, offset)[0]

def validate_mkwloc04(data):
    """Mirror the native PcLocaleBank::Parse structural checks."""
    if len(data) < 24 or len(data) > 16 * 1024 * 1024:
        raise ValueError('Invalid language bank size')
    if data[:8] != b'MKWLOC04':
        raise ValueError('Expected an MKWLOC04 language bank')

    count = _u32(data, 8)
    languages = _u32(data, 12)
    payload = _u32(data, 16)
    if count > 65536 or count == 0:
        raise ValueError('Invalid language bank message count')
    if languages == 0 or languages > 64 or _u32(data, 20) != 0:
        raise ValueError('Invalid language descriptors')

    ids_start = 24 + languages * 8
    if ids_start > len(data):
        raise ValueError('Truncated language descriptors')

    codes = []
    for index in range(languages):
        raw = data[24 + index * 8:32 + index * 8]
        terminator = raw.find(b'\0')
        if terminator <= 0:
            raise ValueError('Invalid language code descriptor')
        try:
            code = raw[:terminator].decode('ascii')
        except UnicodeDecodeError as exc:
            raise ValueError('Non-ASCII language code') from exc
        if not all(c.isascii() and (c.isalnum() or c in '_-') for c in code):
            raise ValueError('Invalid language code')
        if code in codes:
            raise ValueError('Duplicate language code')
        codes.append(code)

    tables_start = ids_start + count * 4
    payload_start = tables_start + count * languages * 16
    if payload_start + payload != len(data) or payload < 2 or (payload & 1):
        raise ValueError('Invalid language bank bounds')

    ids = set()
    for index in range(count):
        ident = _u32(data, ids_start + index * 4)
        if ident in ids:
            raise ValueError('Duplicate language ID')
        ids.add(ident)

    for language in range(languages):
        for race in range(2):
            for index in range(count):
                record = tables_start + ((language + (languages if race else 0)) * count + index) * 8
                offset = _u32(data, record)
                font = _u32(data, record + 4)
                if (offset & 1) or offset >= payload or font > 5:
                    raise ValueError('Invalid language entry')
                start = payload_start + offset
                end = min(len(data), start + 65536)
                terminated = any(data[pos] == 0 and data[pos + 1] == 0
                                 for pos in range(start, end - 1, 2))
                if not terminated:
                    raise ValueError('Unterminated language entry')

    if 'en' not in codes:
        raise ValueError('Language bank needs English fallback')
    return codes, count

def validate_direct_fallback(data, retro_version, menu_catalog):
    if retro_version != '6.14.3':
        raise ValueError(
            'No reviewed localization patch exists for this Retro Rewind version: '
            + str(retro_version)
        )

    codes, _ = validate_mkwloc04(data)

    expected_codes = {
        'es', 'en', 'fr', 'de', 'it', 'nl',
        'cs', 'fi', 'ru', 'tr', 'es-419'
    }

    if set(codes) != expected_codes or len(codes) != len(expected_codes):
        raise ValueError(
            'The 6.14.3 fallback bank does not contain the audited 11-language set.'
        )

    if not isinstance(menu_catalog, dict):
        raise ValueError('Invalid menu translation catalog')

    menu_languages = menu_catalog.get('languages')

    if not isinstance(menu_languages, dict):
        raise ValueError('Invalid menu translation catalog')

    missing = set(codes) - set(menu_languages)

    if missing:
        raise ValueError(
            'Menu catalog is missing fallback languages: '
            + ', '.join(sorted(missing))
        )

    return codes

def main():
    import hashlib,shutil
    from extended_locales import collect,encode
    from bps_patch import apply

    menus,races,characters,audit=collect(ROOT)
    source=encode(menus,races)
    source_sha=hashlib.sha256(source).hexdigest()

    worker=Path(__file__).resolve().parent
    assets=worker/'locales'
    metadata=json.loads((assets/'pack.json').read_text(encoding='utf-8'))
    if metadata.get('localization_status')!='reviewed':
        raise ValueError('El paquete de idiomas no ha completado la revisión para esta versión.')

    required=set(metadata['required_codepoints'])
    if not required.issubset(characters):
        raise ValueError('Las fuentes instaladas no contienen todos los caracteres de los idiomas.')

    pins=json.loads((worker/'pins.json').read_text(encoding='utf-8'))
    retro_version=pins.get('retro',{}).get('version')

    if source_sha == metadata['base_sha256']:
        patch=(assets/'extra-languages.bps').read_bytes()
        if hashlib.sha256(patch).hexdigest()!=metadata['patch_sha256']:
            raise ValueError('El parche de idiomas está dañado.')
        result=apply(source,patch)
        if hashlib.sha256(result).hexdigest()!=metadata['target_sha256']:
            raise ValueError('La verificación del banco de idiomas ha fallado.')
        languages=metadata['languages']
        mode='reviewed-bps'
    else:
        # Use the validated direct locale bank for Retro Rewind 6.14.3.
        menu_path=assets/'menu.json'
        menu_catalog=json.loads(menu_path.read_text(encoding='utf-8'))

        result=source
        languages=validate_direct_fallback(
            result, retro_version, menu_catalog
        )
        mode='direct-mkwloc04-11-language-fallback'

    destination=ROOT/'preview/GameData/Install/RetroRewind/pc_locale'
    destination.mkdir(parents=True,exist_ok=True)
    (destination/'texts.bin').write_bytes(result)
    shutil.copy2(assets/'menu.json',destination/'menu.json')

    report={
        'bytes':len(result),
        'unique_ids':struct.unpack_from('<I',result,8)[0],
        'languages':languages,
        'font_coverage':'verified',
        'base_languages':audit,
        'machine_translated_game_text':metadata['machine_translated_game_text'],
        'transliteration':metadata['transliteration'],
        'localization_mode':mode,
        'generated_source_sha256':source_sha,
        'pinned_base_sha256':metadata['base_sha256']
    }
    (ROOT/'locale-bank-audit.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
    print(json.dumps({
        'bytes':len(result),
        'ids':struct.unpack_from('<I',result,8)[0],
        'languages':languages,
        'font_coverage':'verified',
        'localization_mode':mode
    },ensure_ascii=False))

if __name__=='__main__':
    main()
