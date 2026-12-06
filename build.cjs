const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const assert = require('node:assert/strict');
const { execFileSync } = require('node:child_process');

function build(folder, hostRoot, destination, collection = __dirname) {
  assert(/^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(folder), 'Invalid Applet folder');
  const source = fs.realpathSync(path.join(collection, folder));
  const host = fs.realpathSync(hostRoot);
  const read = (file) => JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, ''));
  const manifest = read(path.join(source, 'extension.json'));
  assert.equal(manifest.updateRepository, 'yukichi-7sai/Applets/' + folder);
  const definition = read(path.join(source, 'build.json'));
  assert(/^Applet\.[A-Za-z0-9.-]+$/.test(definition.directory));
  destination = path.resolve(destination);
  assert(!fs.existsSync(destination), 'Choose a new package directory');
  fs.mkdirSync(path.dirname(destination), { recursive: true });
  const temporary = fs.mkdtempSync(path.join(os.tmpdir(), 'appdock-applet-'));
  const stage = fs.mkdtempSync(path.join(path.dirname(destination), '.applet-package-'));
  const sdk = path.join(temporary, 'AppDock.at365');
  try {
    // Public Applets use the same SDK and compiler configuration as their workspaces.
    fs.symlinkSync(host, sdk, 'junction');
    const work = path.join(temporary, definition.directory);
    fs.cpSync(source, work, { recursive: true });
    const pkg = path.join(temporary, 'package');
    fs.mkdirSync(pkg);
    const run = (file, args) =>
      execFileSync(file, args, { cwd: work, stdio: 'inherit', windowsHide: true });
    const copy = (from, to) => {
      const output = path.join(pkg, to);
      fs.mkdirSync(path.dirname(output), { recursive: true });
      fs.cpSync(path.join(work, from), output, { recursive: true });
    };
    if (definition.project) {
      run('dotnet', [
        'publish',
        definition.project,
        '-c',
        'Release',
        '-r',
        'win-x64',
        '--self-contained',
        'false',
        '--artifacts-path',
        path.join(temporary, 'dotnet-artifacts'),
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        '-o',
        pkg,
      ]);
    }
    for (const config of definition.typescript ?? []) {
      run(process.execPath, [path.join(host, 'node_modules/typescript/bin/tsc'), '-p', config]);
    }
    if (definition.vite)
      run(process.execPath, [
        path.join(host, 'node_modules/vite/bin/vite.js'),
        'build',
        '--config',
        path.join(work, 'vite.config.mjs'),
      ]);
    for (const [from, to] of Object.entries(definition.outputs ?? {})) copy(from, to);
    for (const item of definition.copy ?? []) copy(item, item);
    copy('LICENSE', 'LICENSE');
    copy('extension.json', 'extension.json');
    assert(fs.statSync(path.join(pkg, manifest.entry)).isFile(), 'Missing executable entry');
    const packer = path.join(host, '.artifacts/updater/AppDock.Updater.exe');
    assert(fs.existsSync(packer), 'Build the AppDock host with build-local.bat first');
    run(packer, ['--pack', 'applet', pkg, 'unused', stage]);
    fs.renameSync(stage, destination);
    return read(path.join(destination, 'update.json'));
  } finally {
    if (fs.lstatSync(sdk, { throwIfNoEntry: false })?.isSymbolicLink()) fs.unlinkSync(sdk);
    fs.rmSync(temporary, { recursive: true, force: true });
    fs.rmSync(stage, { recursive: true, force: true });
  }
}
module.exports = { build };
if (require.main === module) {
  try {
    const args = process.argv.slice(2);
    assert.equal(
      args.length,
      3,
      'Use build.cjs <folder> <built AppDock source> <new package directory>',
    );
    console.log(JSON.stringify(build(...args), null, 2));
  } catch (error) {
    console.error(error.message);
    process.exitCode = 1;
  }
}
