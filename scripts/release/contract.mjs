import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync, mkdirSync, existsSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { buildHost, verifyHost } from './sdk.mjs';
import { fileURLToPath } from 'node:url';

export const root = fileURLToPath(new URL('../../', import.meta.url));
export const repo = 'plumrain-io/Aetherfolio';
export const dist = 'plumrain-io/dalamud-repo';
export const project = 'src/Aetherfolio';
export const icon = project + '/Resources/icon.png';
export const zip = 'latest.zip';
export const checksum = zip + '.sha256';
export const record = 'build.json';
export const assets = [zip, checksum, record];
export const sha = data => createHash('sha256').update(data).digest('hex');
export const text = data => new TextDecoder('utf-8', { fatal: true }).decode(data);
export const read = path => text(readFileSync(resolve(root, path)));
export const normalized = s => s.replaceAll('\r\n', '\n').trim();
export const tagPattern = /^v(0|[1-9]\d*)(\.(0|[1-9]\d*)){2}$/;
export const commitPattern = /^[0-9a-f]{40}$/;
export const assetUrl = (tag, name) => 'https://github.com/' + repo + '/releases/download/' + tag + '/' + name;
export const rawUrl = (commit, path) => 'https://raw.githubusercontent.com/' + repo + '/' + commit + '/' + path;

export function version(value) {
    assert(typeof value === 'string' && tagPattern.test('v' + value) &&
        value.split('.').every(n => +n <= 65534), 'Invalid stable Version');
    return { product: value, tag: 'v' + value, assembly: value + '.0' };
}

export function compare(a, b) {
    for (const key of [a, b]) {
        assert(typeof key === 'string' && /^(0|[1-9]\d*)(\.(0|[1-9]\d*)){3}$/.test(key)
            && key.split('.').every(n => +n <= 65535), 'Invalid AssemblyVersion');
    }
    return a.split('.').map((n, i) => n - b.split('.')[i]).find(Boolean) ?? 0;
}

export function notes(markdown, product) {
    const sections = normalized(markdown).split(/^##[ \t]+/m).slice(1);
    const found = sections.filter(s => s.split('\n')[0].trim().replace(/ +- +\d{4}-\d\d-\d\d$/, '') === '[' + product + ']');
    assert.equal(found.length, 1, 'Expected exactly one CHANGELOG section for ' + product);
    const body = found[0].split('\n').slice(1).join('\n').trim();
    assert(body, 'Empty CHANGELOG section');
    return body;
}

// JSON.parse checks syntax. Also reject duplicate (even escaped or case-aliased)
// keys before projecting onto Dalamud's case-insensitive manifest model.
export function parse(source) {
    const value = JSON.parse(source);
    const scopes = [];
    for (const [token] of source.matchAll(/"(?:[^"\\]|\\.)*"\s*:?|[{}]/g)) {
        if (token === '{') scopes.push(new Set());
        else if (token === '}') scopes.pop();
        else if (token.endsWith(':')) {
            const name = JSON.parse(token.slice(0, -1)).toLowerCase();
            assert(!scopes.at(-1).has(name), 'Duplicate JSON key');
            scopes.at(-1).add(name);
        }
    }
    return value;
}

const fields = ['Author','Name','Punchline','Description','RepoUrl','ApplicableVersion',
    'LoadRequiredState','LoadSync','CanUnloadAsync','Tags','InternalName','AssemblyVersion','DalamudApiLevel'];
export function validateManifest(m, expected) {
    assert.deepEqual(Object.keys(m).sort(), [...fields].sort(), 'Unexpected manifest fields');
    for (const key of ['Author','Name','Punchline','Description','ApplicableVersion']) {
        assert(typeof m[key] === 'string' && m[key].trim() && !/^(?:TBD|TODO|\.\.\.)$/i.test(m[key]));
    }
    assert.equal(m.InternalName, 'Aetherfolio');
    assert.equal(m.RepoUrl, 'https://github.com/' + repo);
    assert.equal(m.AssemblyVersion, expected.assembly);
    assert(Number.isInteger(m.DalamudApiLevel) && m.DalamudApiLevel > 0);
    assert(Number.isInteger(m.LoadRequiredState) && typeof m.LoadSync === 'boolean' && typeof m.CanUnloadAsync === 'boolean');
    assert(Array.isArray(m.Tags) && m.Tags.length && m.Tags.every(t => typeof t === 'string' && t.trim()));
    return Object.fromEntries(fields.map(k => [k, m[k]]));
}

export function validatePackage(details, v, manifest, profile) {
    const dll = details.assemblies['Aetherfolio.dll'];
    const core = details.assemblies['Aetherfolio.Core.dll'];
    assert.equal(dll.name, 'Aetherfolio');
    assert.equal(dll.version, v.assembly);
    assert.equal(core.name, 'Aetherfolio.Core');
    assert.equal(dll.references[core.name], core.version);
    assert.equal(Number(dll.references.Dalamud.split('.')[0]), profile.api);
    const actual = validateManifest(parse(details.manifest), v);
    assert.deepEqual(actual, { ...manifest, InternalName: dll.name, AssemblyVersion: dll.version, DalamudApiLevel: profile.api });
    const deps = parse(details.deps);
    assert.deepEqual(Object.keys(deps.libraries).sort(), ['Aetherfolio.Core/' + core.version.split('.').slice(0,3).join('.'),
        'Aetherfolio/' + v.product].sort());
    return actual;
}

export function run(file, args, options = {}) {
    return execFileSync(file, args, { cwd: root, encoding: 'utf8', stdio: ['ignore','pipe','inherit'], ...options })?.trim();
}
export function inspect(dir, binaries) {
    return parse(run('pwsh', ['-NoProfile','-File','scripts/release/package.ps1', binaries ? 'pack' : 'check',
        dir, ...(binaries ? [binaries] : [])]));
}

export function verifyBundle(dir, source, commit, tag, inspection = inspect(dir)) {
    const v = version(tag.slice(1));
    assert.equal(v.tag, tag);
    assert(commitPattern.test(commit) && !/^0+$/.test(commit), 'Missing source SHA');
    const report = parse(read(join(dir, record)));
    const manifest = validatePackage(inspection, v, source.manifest, source.profile);
    verifyHost(source.profile, report.host, inspection.assemblies['Aetherfolio.dll'].references, true);
    assert.deepEqual(report, { commit, ...v, host: report.host, ...inspection });
    assert.equal(read(join(dir, checksum)), inspection.sha256 + '  ' + zip + '\n');
    assert.equal(inspection.sha256, sha(readFileSync(join(dir, zip))));
    return { v, commit, manifest, hash: inspection.sha256, iconHash: inspection.files['images/icon.png'].sha256,
        body: notes(source.changelog, v.product) };
}

export const sourcePaths = { manifest: project + '/Aetherfolio.json', profile: 'scripts/release/cn.json', changelog: 'CHANGELOG.md' };
export function localSource() {
    return { profile: parse(read(sourcePaths.profile)), manifest: parse(read(sourcePaths.manifest)), changelog: read(sourcePaths.changelog) };
}

export function build(host, output) {
    assert(host && output && !existsSync(output), 'Specify a host and a NEW output directory');
    const dir = resolve(output);
    const source = localSource();
    const sdk = buildHost(resolve(host), source.profile);
    const props = ['-p:Configuration=Release', '-p:DalamudHome=' + resolve(host)];
    const dotnet = process.env.AETHERFOLIO_DOTNET_ROOT ? join(process.env.AETHERFOLIO_DOTNET_ROOT,'dotnet.exe') : 'dotnet';
    const show = { stdio: 'inherit' };
    run(dotnet, ['restore','Aetherfolio.slnx','--configfile','NuGet.Config','--force','--no-http-cache', ...props], show);
    const { Properties: p } = parse(run(dotnet, ['msbuild',project + '/Aetherfolio.csproj','-nologo',
        '-getProperty:Version,AssemblyName,TargetDir', ...props]));
    const v = version(p.Version);
    assert.equal(p.AssemblyName, 'Aetherfolio');
    notes(source.changelog, v.product);
    const commit = process.env.GITHUB_ACTIONS === 'true' ? process.env.GITHUB_SHA : null;
    if (process.env.GITHUB_ACTIONS === 'true') {
        assert.equal(run('git',['rev-parse','HEAD']), commit);
        assert.equal(run('git',['status','--porcelain','--ignore-submodules=dirty']), '', 'Dirty checkout');
    }
    run(dotnet, ['build','Aetherfolio.slnx','--no-restore','--disable-build-servers', ...props], show);
    run('pwsh', ['-NoProfile','-File','scripts/build.ps1','-NoBuild','-DalamudHome',resolve(host)], show);
    assert.deepEqual(buildHost(resolve(host), source.profile), sdk, 'Host changed during build');
    mkdirSync(dir, { recursive: true });
    const details = inspect(dir, p.TargetDir);
    validatePackage(details, v, source.manifest, source.profile);
    verifyHost(source.profile, sdk, details.assemblies['Aetherfolio.dll'].references);
    writeFileSync(join(dir, record), JSON.stringify({ commit, ...v, host: sdk, ...details }, null, 2) + '\n');
    writeFileSync(join(dir, checksum), details.sha256 + '  ' + zip + '\n');
    console.log(v.tag, sdk.plan?.provider ?? 'local', sdk.versions['Dalamud.dll'], details.sha256, 'Validated; no deployment.');
}
