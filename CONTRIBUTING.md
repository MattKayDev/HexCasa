# Contributing to HexCasa

Thanks for your interest in contributing to **HexCasa**! Bug fixes, UI polish, ReCasaOS compatibility reports, and new features are all very welcome.

## Getting Started Locally

1. **Fork** the repository and clone your fork.
2. Make sure you have the **.NET 10 SDK** installed.
3. Run HexCasa locally:
   ```bash
   dotnet run --urls http://0.0.0.0:5080
   ```
4. Open `http://localhost:5080` and click **Preview in Demo Mode** (no CasaOS server required for UI testing) or point it at your own CasaOS / ReCasaOS instance.

## Branch & Pull Request Guidelines

- **Always branch off `main`** using a clear prefix:
  - `feat/<short-name>` for new features
  - `fix/<short-name>` for bug fixes
  - `docs/<short-name>` for documentation
- Keep PRs focused on a single feature or fix so they are easy to review.
- Make sure `dotnet build` succeeds with **0 errors**.
- Include a short summary of what changed and screenshots/GIFs for UI changes.
- All PRs into `main` require review and approval from `@MattKayDev` (Code Owner) before merging.

## Questions or Big Ideas?

Before starting a large feature, feel free to open a thread in [GitHub Discussions](https://github.com/MattKayDev/HexCasa/discussions) or an [Issue](https://github.com/MattKayDev/HexCasa/issues) so we can align on the approach!
