// Shared browser test teardown.
export async function launchTestBrowser(t, server, launch) {
  t.after(() => new Promise(resolve => server.close(resolve)));
  const browser = await launch();
  t.after(() => browser.close());
  return browser;
}
