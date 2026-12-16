# MeasurementBrowser

`dotnet run --project tools/MeasurementBrowser -- observe-browser <absolute-browser-path>` uses Microsoft.Playwright 1.56.0 to launch the specified Chromium in headless mode. It emits JSON containing the observed browser version, the file SHA-256, and the Playwright package version. Invalid paths, launch failures, and differing hashes before and after the observation return exit code 1, empty stdout, and `invalid-input` on stderr.

This is an observation component. It does not create a plan, authenticate registration, validate a source commit, or approve an execution. Comparing the file hash before and after launch detects a persistent change but does not prove the binary was never replaced during the interval. The future plan integration must establish its own file identity and privacy guarantees.

The browser comparison runs only in the public playground Chromium job, using its existing JS Playwright 1.56.1 and Chromium 1194 installation. It compares the version and SHA-256 from both paths for the same binary. The test does not establish equivalent browser behavior beyond version observation. Microsoft.Playwright 1.56.0 and its Microsoft.Bcl.AsyncInterfaces 6.0.0 dependency use MIT licenses; retain their notices when distributing these packages.
