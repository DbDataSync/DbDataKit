import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_test_waits as check  # noqa: E402

FIXED = """    [Fact]
    public async Task The_status_changes()
    {
        Start();
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        Assert.Equal("done", Status());
    }
"""
POLLED = """    [Fact]
    public async Task The_status_changes()
    {
        Start();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (Status() != "done" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }
        for (var i = 0; i < 100 && Status() != "done"; i++) await Task.Delay(100);
        await Task.Delay(Timeout.Infinite, token);
        if (await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(30))) != done.Task) throw new TimeoutException();
        Assert.Equal("done", Status());
    }
"""
ON_PURPOSE = """    [Fact]
    public async Task The_waiter_waits()
    {
        var waiter = Start();
        // on purpose: the waiter does not finish while the slot is held, which no event says
        await Task.Delay(100);
        Assert.False(waiter.IsCompleted);
    }
"""
TEST = "Shared/tests/A.Tests/WaitTests.cs"
STORY_FIXED = """test('the instance opens', async ({ page }) => {
  save()
  await new Promise((resolve) => setTimeout(resolve, 3000))   // the host reads it every second
  await page.waitForTimeout(3000)
  await page.goto(url)
})
"""
STORY_WAITS = """test.setTimeout(120_000)

async function waitFor(url: string) {
  for (let i = 0; i < 120; i++) {
    if (await answers(url)) return
    await new Promise((resolve) => setTimeout(resolve, 500))
  }
}

test('the instance opens', async ({ page }) => {
  for (let i = 0; i < 120 && !(await answers(url)); i++) await new Promise((r) => setTimeout(r, 500))
  await Promise.race([exited, new Promise((resolve) => setTimeout(resolve, 15_000))])
  const timer = setTimeout(() => controller.abort(), 5000)
  await expect(async () => {
    await page.goto(url)
    await expect(page.locator('p.notice')).toContainText('served', { timeout: 5_000 })
  }).toPass({ timeout: 60_000 })
})
"""
STORY = "DbDataKit/tests/A.Web.Tests/tests/instance.spec.ts"


class CheckTestWaits(unittest.TestCase):
    def check(self, files, baseline=None):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root, True)
        if baseline is not None:
            files = dict(files, **{check.BASELINE: baseline})
        for rel, text in files.items():
            path = os.path.join(root, rel)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as f:
                f.write(text)
        return check.check(root, [p for p in files if p != check.BASELINE])

    def test_a_fixed_sleep_in_a_test_is_named_with_its_line(self):
        problems, _ = self.check({TEST: FIXED})
        self.assertEqual(2, len(problems))
        self.assertIn(f"{TEST}:5:", problems[1])

    def test_a_sleep_between_two_reads_of_a_condition_a_bound_and_a_wait_forever_are_not_counted(self):
        self.assertEqual(([], []), self.check({TEST: POLLED}))

    def test_a_sleep_that_says_it_is_on_purpose_is_not_counted_and_product_code_is_not_read(self):
        self.assertEqual(([], []), self.check({TEST: ON_PURPOSE, "Shared/src/A/Host.cs": FIXED}))

    def test_a_browser_story_that_sleeps_is_named_and_one_that_polls_bounds_or_retries_is_not(self):
        problems, _ = self.check({STORY: STORY_FIXED})
        self.assertEqual(3, len(problems))
        self.assertIn(f"{STORY}:3:", problems[1])
        self.assertIn(f"{STORY}:4:", problems[2])
        self.assertEqual(([], []), self.check({STORY: STORY_WAITS, "DbDataKit/web/src/app.ts": STORY_FIXED,
                                               "Shared/web/node_modules/x/tests/a.spec.ts": STORY_FIXED}))

    def test_the_baseline_tolerates_its_count_and_fails_when_the_file_has_fewer(self):
        problems, tolerated = self.check({TEST: FIXED}, f"# sleeps\n{TEST}: 1\n")
        self.assertEqual(([], [f"{TEST}: 1 (baseline)"]), (problems, tolerated))
        problems, _ = self.check({TEST: POLLED}, f"{TEST}: 1\n")
        self.assertEqual(1, len(problems))
        self.assertIn("delete its line", problems[0])
        problems, _ = self.check({TEST: FIXED + FIXED}, f"{TEST}: 3\n")
        self.assertIn("lower it", problems[0])


if __name__ == "__main__":
    unittest.main()
