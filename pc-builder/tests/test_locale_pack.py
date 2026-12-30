from pathlib import Path
import hashlib,json,re,unittest,struct,sys

ROOT=Path(__file__).resolve().parents[2]
PACK=ROOT/'pc-builder/worker/locales'
sys.path.insert(0,str(ROOT/'pc-builder/worker'))
import make_locale_bank


class LocalePackTests(unittest.TestCase):
    def test_public_pack_has_completed_review_status(self):
        metadata=json.loads((PACK/'pack.json').read_text(encoding='utf-8'))
        self.assertEqual(metadata['localization_status'],'reviewed')
        self.assertEqual(metadata['reviewed_languages'],['ca','gl','eu'])
        self.assertGreaterEqual(metadata['review_revision'],2)
        for code in metadata['reviewed_languages']:self.assertGreater(metadata['reviewed_game_spans'][code],0)

    def test_installer_runtime_and_patch_offer_the_same_languages(self):
        metadata=json.loads((PACK/'pack.json').read_text(encoding='utf-8'))
        header=(ROOT/'runtime/include/pc_locale_catalog.h').read_text(encoding='utf-8')
        native=re.findall(r'Language\{"([^"]+)"',header)
        installer=(ROOT/'pc-builder/Installer/Program.cs').read_text(encoding='utf-8')
        declared=re.search(r'LanguageCodes\s*=\s*\[([^\]]+)\]',installer).group(1)
        self.assertEqual(native,metadata['languages'])
        self.assertEqual(re.findall(r'"([^"]+)"',declared),native)
        self.assertEqual(hashlib.sha256((PACK/'extra-languages.bps').read_bytes()).hexdigest(),metadata['patch_sha256'])

    def test_every_native_pc_message_has_a_translation(self):
        pattern=re.compile(r'T\(u"((?:[^"\\]|\\.)*)"\s*,u"((?:[^"\\]|\\.)*)"\s*,u"((?:[^"\\]|\\.)*)"\s*,u"((?:[^"\\]|\\.)*)"\s*,u"((?:[^"\\]|\\.)*)"\s*\)')
        expected=set()
        for directory in [ROOT/'runtime/include',ROOT/'runtime/src']:
            for path in directory.rglob('*'):
                if path.suffix in ('.h','.cpp','.inl'):
                    expected.update(json.loads('"'+item[1]+'"') for item in pattern.findall(path.read_text(encoding='utf-8')))
        document=json.loads((PACK/'menu.json').read_text(encoding='utf-8'))
        metadata=json.loads((PACK/'pack.json').read_text(encoding='utf-8'))
        allowed=set(metadata['required_codepoints'])
        self.assertEqual(set(document['languages']),set(metadata['languages']))
        for code,entries in document['languages'].items():
            with self.subTest(language=code):
                self.assertEqual(set(entries),expected)
                for text in entries.values():
                    self.assertIsInstance(text,str)
                    self.assertNotIn('\0',text)
                    self.assertNotIn('\x1a',text)
                    self.assertTrue({ord(c) for c in text if ord(c)>32}.issubset(allowed))


class LocaleBankFormatTests(unittest.TestCase):
    @staticmethod
    def make_bank(codes=("en", "es")):
        count = 1
        payload = bytes([65, 0, 0, 0])
        data = bytearray(struct.pack(
            "<8sIIII", b"MKWLOC04", count, len(codes), len(payload), 0
        ))

        for code in codes:
            data.extend(code.encode("ascii").ljust(8, bytes([0])))

        data.extend(struct.pack("<I", 1234))

        # One menu and one race entry per language.
        for _ in range(len(codes) * 2):
            data.extend(struct.pack("<II", 0, 0))

        data.extend(payload)
        return bytes(data)

    def test_valid_mkwloc04_bank_is_accepted(self):
        codes, count = make_locale_bank.validate_mkwloc04(self.make_bank())
        self.assertEqual(codes, ["en", "es"])
        self.assertEqual(count, 1)

    def test_duplicate_language_codes_are_rejected(self):
        with self.assertRaisesRegex(ValueError, "Duplicate language code"):
            make_locale_bank.validate_mkwloc04(self.make_bank(("en", "en")))

    def test_missing_english_fallback_is_rejected(self):
        with self.assertRaisesRegex(ValueError, "English fallback"):
            make_locale_bank.validate_mkwloc04(self.make_bank(("es", "fr")))

    def test_invalid_font_index_is_rejected(self):
        data = bytearray(self.make_bank())
        # Header + two language descriptors + one message ID.
        first_table = 24 + 2 * 8 + 4
        struct.pack_into("<I", data, first_table + 4, 6)

        with self.assertRaisesRegex(ValueError, "Invalid language entry"):
            make_locale_bank.validate_mkwloc04(bytes(data))

    def test_truncated_bank_is_rejected(self):
        with self.assertRaises(ValueError):
            make_locale_bank.validate_mkwloc04(b"MKWLOC04")

    def test_direct_fallback_accepts_supported_pack_and_complete_catalog(self):
        codes = ("es", "en", "fr", "de", "it", "nl", "cs", "fi", "ru", "tr", "es-419")
        bank = self.make_bank(codes)
        catalog = {"languages": {code: {} for code in codes}}

        result = make_locale_bank.validate_direct_fallback(
            bank, "6.14.3", catalog
        )

        self.assertEqual(result, list(codes))

    def test_direct_fallback_rejects_unreviewed_pack_version(self):
        with self.assertRaisesRegex(ValueError, "No reviewed localization patch"):
            make_locale_bank.validate_direct_fallback(
                b"", "6.14.4", {"languages": {}}
            )

    def test_direct_fallback_rejects_unexpected_language_set(self):
        with self.assertRaisesRegex(ValueError, "audited 11-language set"):
            make_locale_bank.validate_direct_fallback(
                self.make_bank(),
                "6.14.3",
                {"languages": {"en": {}, "es": {}}}
            )

    def test_direct_fallback_rejects_missing_menu_language(self):
        codes = ("es", "en", "fr", "de", "it", "nl", "cs", "fi", "ru", "tr", "es-419")
        catalog = {
            "languages": {
                code: {} for code in codes if code != "es-419"
            }
        }

        with self.assertRaisesRegex(ValueError, "Menu catalog is missing fallback languages"):
            make_locale_bank.validate_direct_fallback(
                self.make_bank(codes), "6.14.3", catalog
            )
if __name__=='__main__':unittest.main()
