const { execFileSync } = require('node:child_process');
const path = require('node:path');

module.exports = async function checkPackagedHelper(context) {
  if (process.platform !== 'win32' || context.electronPlatformName !== 'win32') {
    return;
  }

  const { appOutDir, packager } = context;
  const executable = path.join(appOutDir, `${packager.appInfo.productFilename}.exe`);
  const archive = path.join(appOutDir, 'resources', 'app.asar');
  const environment = { ...process.env, ELECTRON_RUN_AS_NODE: '1' };
  delete environment.NODE_PATH;
  delete environment.NODE_OPTIONS;

  const probe = `
    const path = require('node:path');
    const { createRequire } = require('node:module');
    const archive = process.argv[1];
    const entry = path.join(archive, 'enrollment.cjs');
    const fromPackage = createRequire(entry);
    for (const name of ['dev-tunnels-connections', 'dev-tunnels-ssh', 'dev-tunnels-ssh-tcp']) {
      const location = fromPackage.resolve('@microsoft/' + name);
      if (!location.startsWith(archive + path.sep)) {
        throw new Error(name + ' resolved outside the packaged helper');
      }
    }
    fromPackage(entry);
    fromPackage(path.join(archive, 'automatic.cjs'));
    console.log('Packaged helper loaded its Dev Tunnels dependencies');
  `;

  const output = execFileSync(executable, ['-e', probe, archive], {
    cwd: appOutDir,
    env: environment,
    encoding: 'utf8',
    timeout: 30_000,
    windowsHide: true,
  });
  if (!output.includes('Packaged helper loaded its Dev Tunnels dependencies')) {
    throw new Error('The packaged Windows helper did not complete its startup check.');
  }
  console.log(output.trim());
};
