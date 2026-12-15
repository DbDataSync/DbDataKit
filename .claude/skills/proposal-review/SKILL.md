---
name: proposal-review
description: Take the owner through open proposed decisions (<SLUG>-P<n>) in planning/ quickly. Use when the owner asks to go through, answer, confirm or clear open proposals.
---

# Reviewing proposals with the owner

1. **Collect.** List the open proposals in `planning/*.md` (on `dev`, where planning lands; fetch it first). Leave out those the owner gave to another session.
2. **Sort by likely answer.** For each one, use the owner's recent answers, the docs and the plans to judge how sure its answer is:
   - **Known:** it follows a position the owner has taken ("as built", "no compatibility code", "no child processes", "simple permissions").
   - **Lean:** there is a clear recommendation, but it is a real choice.
   - **Open:** a design question that needs discussion.
3. **Batch.** Group known proposals that are alike (same subject or same kind of choice) into batches of 3–4. Show each as: id, one line on what it decides, the recommendation, and which earlier answer it follows. Ask for one word ("confirmed", "as built") per batch.
4. **Then by impact.** After the known batches, take lean and open proposals one at a time, the most urgent first (blocking a task, then blocking a merge, then the rest). Give each its context, a concrete scenario, the options and a recommendation.
5. **Record.** Note each answer as it comes, in the owner's words, along with any follow-ups ("confirmed, with a follow-up on X"). Have a reviewer record them in batches: the proposal leaves the subject file, the outcome goes into its product doc, and the commit message says `answered by the owner: <answer>`. Answers to proposals that exist only on `next` go as a pull request into `next`. A follow-up becomes an open design or a new proposal, never dropped.
6. **Check the numbering.** When the proposal's own option numbers differ from how you put it to the owner, record the option the owner meant and say so.
