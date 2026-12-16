export async function closeTestBrowserAndServer(browser, server) {
  const errors = [];
  // A failed browser close may leave its process running; retain the error for the test.
  try { if (browser) await browser.close(); } catch (error) { errors.push(error); }
  try { server.closeAllConnections(); } catch (error) { errors.push(error); }
  try { await new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve())); }
  catch (error) { errors.push(error); }
  if (errors.length === 1) throw errors[0];
  if (errors.length > 1) throw new AggregateError(errors, 'Browser test cleanup failed.');
}

// Browser and server are owned by the test; register cleanup before launching.
export async function launchTestBrowser(t, server, launch) {
  let browser;
  t.after(() => closeTestBrowserAndServer(browser, server));
  browser = await launch();
  return browser;
}
