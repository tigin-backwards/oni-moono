"""scripts/workshop-tags.py: the tag checks (the uploader's list, Steam's limits), tags compared
as a set, SteamUGCDetails_t's offsets as the launcher reads them, the public details' parse, and
the refusals that come before Steam starts."""

import io, json, unittest
from contextlib import redirect_stderr, redirect_stdout
from unittest import mock

import helpers

tags = helpers.script('workshop-tags.py')
PLANNED = ['tweaks', 'Base Game', 'Spaced Out!', 'The Frosty Planet Pack', 'The Bionic Booster Pack', 'The Prehistoric Planet Pack', 'The Aquatic Planet Pack']


class CheckTags(unittest.TestCase):
    def test_planned_tags_pass(self):
        self.assertEqual(tags.check_tags(PLANNED), [])

    def test_every_uploader_tag_passes(self):
        self.assertEqual(tags.check_tags(list(tags.KNOWN_TAGS)), [])

    def test_unknown_tag_refused_unless_allowed(self):
        self.assertIn('--allow-unknown', tags.check_tags(['moono'])[0])
        self.assertEqual(tags.check_tags(['moono'], allow_unknown=True), [])

    def test_wrong_case_suggests_the_tag(self):
        self.assertIn('did you mean "tweaks"', tags.check_tags(['Tweaks'])[0])

    def test_comma_refused_even_when_unknown_allowed(self):
        problems = tags.check_tags(['a,b'], allow_unknown=True)
        self.assertEqual(len(problems), 1)
        self.assertIn('comma', problems[0])

    def test_length_counts_utf8_bytes(self):
        self.assertEqual(tags.check_tags(['x' * 255], allow_unknown=True), [])
        self.assertIn('longer than 255', tags.check_tags(['x' * 256], allow_unknown=True)[0])
        self.assertIn('longer than 255', tags.check_tags(['é' * 128], allow_unknown=True)[0])

    def test_unprintable_empty_duplicate_and_none(self):
        self.assertIn("isn't printable", tags.check_tags(['a\tb'], allow_unknown=True)[0])
        self.assertEqual(tags.check_tags([''], allow_unknown=True), ['an empty tag'])
        self.assertIn('given twice', tags.check_tags(['tweaks', 'tweaks'])[0])
        self.assertEqual(tags.check_tags([]), ['no tags given'])


class SameTags(unittest.TestCase):
    def test_order_does_not_count(self):
        self.assertTrue(tags.same_tags(PLANNED, list(reversed(PLANNED))))

    def test_a_dropped_tag_counts(self):
        self.assertFalse(tags.same_tags(['tweaks', 'a,b'], ['tweaks']))


class Offsets(unittest.TestCase):
    def test_linux_packing_matches_the_launcher(self):
        # LauncherSteam.Parse: owner at Align(24 + 129 + 8000, 8) with Pack 4.
        at = tags.ugc_details_offsets(4)
        self.assertEqual(at['owner'], 8156)
        self.assertEqual(at['visibility'], 8176)
        self.assertEqual(at['tags'], 8183)

    def test_windows_packing(self):
        at = tags.ugc_details_offsets(8)
        self.assertEqual(at['owner'], 8160)
        self.assertEqual(at['tags'], 8187)


class PublicDetails(unittest.TestCase):
    def reply(self, entry):
        body = io.BytesIO(json.dumps({'response': {'publishedfiledetails': [entry]}}).encode())
        opener = mock.MagicMock()
        opener.return_value.__enter__.return_value = body
        return opener

    def test_tags_from_the_entry(self):
        opener = self.reply({'result': 1, 'tags': [{'tag': 'tweaks'}, {'tag': 'Base Game'}]})
        result, got, _ = tags.public_details(3837112063, opener)
        self.assertEqual((result, got), (1, ['tweaks', 'Base Game']))
        request = opener.call_args[0][0]
        self.assertEqual(request.data, b'itemcount=1&publishedfileids%5B0%5D=3837112063')

    def test_private_or_deleted(self):
        self.assertEqual(tags.public_details(1, self.reply({'result': 9}))[:2], (9, []))


class Refusals(unittest.TestCase):
    def run_main(self, *argv):
        out, err = io.StringIO(), io.StringIO()
        with (
            mock.patch.object(tags, 'Steam', side_effect=AssertionError('Steam started')),
            mock.patch.object(tags, 'public_details', return_value=(1, [], {})),
            redirect_stdout(out),
            redirect_stderr(err),
        ):
            try:
                code = tags.main(list(argv))
            except SystemExit as e:
                code = e.code
        return code, out.getvalue() + err.getvalue()

    def test_bad_tags_refused_before_steam(self):
        code, _ = self.run_main('1', 'tweaks', 'a,b')
        self.assertIn('comma', str(code))

    def test_dry_run_prints_the_plan_without_steam(self):
        code, out = self.run_main('1', *PLANNED, '--dry-run')
        self.assertEqual(code, 0)
        self.assertIn('as app 636750', out)

    def test_delete_refuses_the_real_item(self):
        code, _ = self.run_main('--delete', str(tags.REAL_ITEM))
        self.assertIn("Moono's item", str(code))

    def test_game_app_refused_while_windows_plays(self):
        with mock.patch.object(tags, 'windows_in_oni', return_value=True):
            code, _ = self.run_main('--create-test-item')
        self.assertIn('collide', str(code))

    def test_modes_go_alone(self):
        code, _ = self.run_main('--show', '--delete', '1')
        self.assertEqual(code, 2)


if __name__ == '__main__':
    unittest.main()
