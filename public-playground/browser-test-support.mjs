// Browser and server are owned by the test; register cleanup before launching.
export async function launchTestBrowser(t, server, launch) {
  let browser;
  t.after(async () => {
    try { if (browser) await browser.close(); }
    finally {
      try { server.closeAllConnections(); }
      finally { await new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve())); }
    }
  });
  browser = await launch();
  return browser;
}
