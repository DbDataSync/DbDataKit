# CTRIMAGE-10 (work in progress)

## Built so far

- nothing yet; plan: one `images` job in `suite-release.yml` builds `dist/images` (base, four services, runtime) and the export layer on the
  Gateway's image, checks them, pushes them (a dry run pushes to a registry on the runner), and writes `images.json` (`dist/release_images.py`);
  a `host` job releases `DbDataHost` (`DbDataHost/dist.json`) with `images.json` as an asset; the Runner's and the Workspace's releases write the
  runtime image's digest into `sandbox/runtimes.yaml` and `sandbox/runtimes.wslc.yaml` of their zips.

## Open questions

## Defaults taken
