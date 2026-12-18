# CONFIG-4b: the rest of CONFIG-4

Started from backup/config-4 (PR #664), which the owner's answer to CONFIG-P5 finished.

Built so far: nothing.

Left, in this order:
1. Fields for the Runner's channels and require_trial_run on PublishingSettings.tsx.
2. The Workspace's copy of its part, its outbound list, require_signatures and require_trial_run in a settings file of the copy.
3. The Gateway's host-name list and signature setting.
4. The host's egress lists pushed by the console through the host API (a call only the console's container may make); a host with no console container.
5. Runner slot bindings with their posture confirmation and the per-binding, per-channel permission to run without the sandbox.

Choices: none yet.
