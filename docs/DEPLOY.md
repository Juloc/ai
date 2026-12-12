# Deploying the app

## The images

GitHub builds two images when a tag `vX.Y.Z` (a release) or `vX.Y.Z-dev.N` (a dev release) is pushed (`.github/workflows/docker.yml`): the app, `ghcr.io/juloc/ai`, and the Codex container, `ghcr.io/juloc/ai-codex` (docs/CODEX-SIDECAR.md). Both are public (the owner's decision of 2026-12-11; no secret is in them), so a machine pulls them without a login. The workflow refuses a tag that differs from `<Version>` in `Directory.Build.props`. Every image gets its version as a tag; `latest` follows the newest release and is never set by a `-dev` tag.

## The store of JulOS

`store/install.json` is the `install` block of the catalogue of the docker-app (its `INSTALL-CONTRACT.md`): label, image, the Compose file with `{{image}}` where the app's image goes, service `ai`, port 8080, the volume `data` and the user id 1654 of the app image (the `APP_UID` of the .NET runtime image). The catalogue builder reads it at the tag `v<version>` of each release, so a change to it takes effect with the next tag. The Compose file in it is the one of the repository (`docker-compose.yml`) with the images instead of the build, the app on the networks `proxy` and `default`, and PostgreSQL 18.7.

The contract names ONE image per app (`{{image}}`, replaced by `name@<fingerprint>` of the chosen version). The Codex container is therefore pinned in the file itself: `ghcr.io/juloc/ai-codex:<version>`, the same version as the tag (the catalogue reads the file at that tag). The workflow refuses a tag whose `store/install.json` names another Codex version, so a release bumps `<Version>` and this line together.

The entry of the app in `catalog/sources.json` of the docker-app (`{id: "ai", repo, image: "ghcr.io/juloc/ai"}`) belongs to that repository.

## On your own machine

`docker compose up -d --build` builds both images from this repository and starts the app with its database (README, Install).
