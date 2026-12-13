"""ci/game-content.json and ci/game-refs.json: every platform on the build the branch targets.

A game update that retargets the branch (docs/GAME-UPDATES.md §5) but leaves out one platform's
refs fails here, at update time, instead of in that platform's CI days later."""

import json, os, re, unittest

import helpers

content = helpers.script('fetch-game-content.py')


def target_build():
    """The build Directory.Build.props compiles against (its frozen Linux install)."""
    with open(os.path.join(helpers.ROOT, 'Directory.Build.props'), encoding='utf-8') as f:
        found = re.findall(r'oni-linux-([0-9]+)</OniGameDir>', f.read())
    assert len(found) == 1, f'Directory.Build.props: expected one OniGameDir build, found {found}'
    return found[0]


class GameContent(unittest.TestCase):
    def test_the_manifests_default_to_the_target_build(self):
        build = target_build()
        self.assertEqual(content.manifest()['default_build'], build, 'ci/game-content.json default_build')
        with open(os.path.join(helpers.ROOT, 'ci', 'game-refs.json'), encoding='utf-8') as f:
            refs = json.load(f)
        self.assertEqual(refs['default_build'], build, 'ci/game-refs.json default_build')
        self.assertIn(build, refs['builds'], 'ci/game-refs.json builds')

    def test_every_platform_has_the_target_build(self):
        build = target_build()
        m = content.manifest()
        self.assertTrue(build in m['builds'], 'ci/game-content.json: no Linux stripped build (docs/GAME-UPDATES.md §5)')
        # A platform's own default_build is a stopgap while its refs lag (as macos's once did):
        # it fails here until it names the target build or is dropped.
        lagging = m.get('macos', {}).get('default_build', build)
        self.assertEqual(
            lagging,
            build,
            f'ci/game-content.json: macos default_build {lagging} lags the target build {build}; '
            'upload its Mac refs (docs/GAME-UPDATES.md §5, "Mac refs") and drop the macos default_build',
        )
        mac = m.get('macos', {}).get('builds', {})
        self.assertTrue(build in mac, 'ci/game-content.json: no macos build (docs/GAME-UPDATES.md §5, "Mac refs")')
        # Every part a macOS workflow fetches: the stripped bundle and shader pack (checked by
        # manifest()), the original player's bundle and the banks.
        for part in ('shaders', 'player', 'banks'):
            self.assertTrue(part in mac[build], f'ci/game-content.json: macos build {build} has no {part}')


if __name__ == '__main__':
    unittest.main()
