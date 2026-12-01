# Validation results — 2026-09-09

| Validation | Result | Evidence / limitation |
|---|---|---|
| Shared native byte pump | **12 tests passed** | Compiled and executed on Linux using C++20, `-Wall -Wextra -Werror -O2` |
| Synthetic >4 GB / 10 GiB counters | Passed within the native suite | In-memory counter simulation, not real media or disk throughput |
| Source structure checks | See `source-validation.json` | XML, XAML handlers, project references and actual SQLite SQL; not C# compilation |
| .NET Core / infrastructure / CLI build | **Not run** | No .NET SDK; SDK download blocked |
| Native Windows WPD build | **Not run** | No Windows SDK / MSVC environment |
| Managed reliability/integration tests | **Not run** | Authored tests require .NET SDK |
| WPF runtime / UI smoke | **Not run** | Requires Windows interactive desktop |
| Actual local 10 GiB write test | **Not run** | Opt-in managed test supplied |
| Physical iPhone enumeration/copy/recovery | **Not run** | No attached iPhone or Windows machine |
| LocalSend benchmark | **Not run** | No phone/Wi-Fi test environment |
| Explorer benchmark | **Not run** | No Windows/iPhone environment |
| Windows Photos benchmark | **Not run** | No Windows/iPhone environment |
| Application USB throughput benchmark | **Not run** | No Windows/iPhone environment |
| Installer compilation/install/uninstall | **Not run** | Inno Setup recipe supplied; no Windows installer binary |

No estimated throughput is presented as a measurement. No architecture/hardware
gate is marked passed. This source is a validation-stage implementation, not a
production-quality release.
