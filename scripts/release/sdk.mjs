import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { appendFileSync, existsSync, lstatSync, mkdirSync, readFileSync, readdirSync, unlinkSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const here = fileURLToPath(new URL('.', import.meta.url));
const sdkFiles = ['Dalamud.dll', 'Dalamud.Bindings.ImGui.dll', 'Lumina.dll', 'Lumina.Excel.dll',
    'FFXIVClientStructs.dll', 'InteropGenerator.Runtime.dll', 'HexaGen.Runtime.dll', 'cimgui.dll'];
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
const revisionPattern = /^[0-9a-f]{40}$/;
const tagPattern = /^[A-Za-z0-9][A-Za-z0-9._+-]*$/;
const digestPattern = /^[0-9a-f]{64}$/;
const versionPattern = /^\d+\.\d+\.\d+\.\d+$/;
const maxArchive = 256 * 1024 * 1024;
const api = repo => 'https://api.github.com/repos/' + repo;
const raw = (repo, sha) => 'https://raw.githubusercontent.com/' + repo + '/' + sha + '/';
const positive = n => Number.isSafeInteger(n) && n > 0;
const json = bytes => JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes));

function source(config, provider) {
    const spec = config.sources[provider];
    assert(positive(config.api) && spec?.asset === 'latest.7z', 'Unknown CN SDK source');
    if (provider === 'soil') {
        assert(spec.repo === 'Dalamud-DailyRoutines/Dalamud' && spec.channel === 'latest', 'Unexpected Soil source');
    } else {
        assert(provider === 'ottercorp' && spec.repo === 'ottercorp/dalamud-distrib' &&
            spec.branch === 'main', 'Unexpected OtterCorp source');
    }
    return spec;
}

// Public metadata only. Binary and raw downloads use the Windows network stack.
export async function download(url, limit = 2 * 1024 * 1024, request = fetch, pause = delay) {
    if (!url.startsWith('https://api.github.com/') || url.includes('/releases/assets/')) {
        return execFileSync('pwsh', ['-NoProfile','-File',join(here,'download.ps1'),url,String(limit)],
            { maxBuffer: limit, stdio: ['ignore','pipe','inherit'] });
    }
    for (let attempt = 1; ; attempt++) {
        try {
            const res = await request(url, { redirect: 'error', signal: AbortSignal.timeout(20000) });
            if (!res.ok) {
                await res.body?.cancel();
                throw Object.assign(new Error('HTTP ' + res.status), { status: res.status });
            }
            assert(Number(res.headers.get('content-length')) <= limit, 'Oversized SDK metadata');
            const bytes = Buffer.from(await res.arrayBuffer());
            assert(bytes.length <= limit, 'Oversized SDK metadata');
            return bytes;
        } catch (error) {
            const transient = error.name === 'TimeoutError' || error instanceof TypeError ||
                [408,429,500,502,503,504].includes(error.status);
            if (!transient || attempt === 3) throw new Error('SDK request failed for ' + url + ': ' + error.message);
            await pause(1000 * attempt);
        }
    }
}

export async function resolveHost(config, provider = config.default, revision = '', get = download) {
    const { repo, asset, branch, channel } = source(config, provider);
    const base = api(repo);
    let plan;
    if (provider === 'soil') {
        if (revision) assert.match(revision, tagPattern, 'Expected a stable Soil tag');
        const release = json(await get(base + '/releases/' + (revision ? 'tags/' + revision : channel)));
        assert(release.draft === false && release.prerelease === false && (!revision || release.tag_name === revision),
            'Not the requested stable release');
        const matches = release.assets.filter(a => a.name === asset);
        assert(matches.length === 1 && matches[0].state === 'uploaded', 'Expected one uploaded ' + asset);
        const a = matches[0];
        if (a.digest != null) assert.match(a.digest, /^sha256:[0-9a-f]{64}$/, 'Bad asset digest');
        plan = { provider, repo, tag: release.tag_name, releaseId: release.id, assetId: a.id,
            url: a.browser_download_url, size: a.size, digest: a.digest?.slice(7) ?? null };
    } else {
        if (revision) assert.match(revision, revisionPattern, 'Expected a full OtterCorp commit SHA');
        const commit = revision || json(await get(base + '/commits/' + branch)).sha;
        assert.match(commit, revisionPattern);
        const version = json(await get(raw(repo,commit) + 'version'));
        const meta = json(await get(base + '/contents/' + asset + '?ref=' + commit));
        assert(meta.name === asset && meta.type === 'file', 'Missing SDK blob');
        plan = { provider, repo, commit, version: version.AssemblyVersion, blob: meta.sha,
            url: raw(repo,commit) + asset, size: meta.size };
        if (meta.download_url) assert.equal(meta.download_url, plan.url, 'Wrong SDK commit');
    }
    verifyPlan(config, plan);
    return plan;
}

function verifyPlan(config, plan) {
    const { provider, repo, size } = plan;
    const spec = source(config, provider);
    assert(repo === spec.repo && positive(size) && size <= maxArchive, 'Bad SDK archive metadata');
    if (provider === 'soil') {
        const { tag, releaseId, assetId, digest } = plan;
        assert.match(tag, tagPattern);
        assert(positive(assetId) && positive(releaseId), 'Missing release/asset identity');
        if (digest !== null) assert.match(digest, digestPattern);
        const url = 'https://github.com/' + repo + '/releases/download/' + tag + '/' + spec.asset;
        assert.deepEqual(plan, { provider, repo, tag, releaseId, assetId, url, size, digest }, 'Unexpected Soil asset URL or fields');
    } else {
        const { commit, version, blob } = plan;
        assert.match(commit, revisionPattern);
        assert.match(blob, revisionPattern);
        assert.match(version, versionPattern);
        const url = raw(repo,commit) + spec.asset;
        assert.deepEqual(plan, { provider, repo, commit, version, blob, url, size }, 'Unexpected OtterCorp URL or fields');
    }
}

export function cacheKey(plan) {
    return 'af-sdk-v1-' + plan.provider + '-' + sha256(JSON.stringify(plan));
}

export function verifyArchive(plan, bytes, expected = '') {
    assert.equal(bytes.length, plan.size, 'SDK archive size mismatch');
    assert.equal(bytes.subarray(0,6).toString('hex'), '377abcaf271c', 'Not a 7z archive');
    const actual = sha256(bytes);
    if (expected) assert.equal(actual, expected, 'Historical archive SHA-256 mismatch');
    if (plan.provider === 'ottercorp') {
        const blob = createHash('sha1').update('blob ' + bytes.length + '\0').update(bytes).digest('hex');
        assert.equal(blob, plan.blob, 'Git blob mismatch');
    } else if (plan.digest) {
        assert.equal(actual, plan.digest, 'Upstream SHA-256 mismatch');
    }
    return actual;
}

export async function acquire(config, plan, cache, archive = '', expected = '', get = download) {
    verifyPlan(config, plan);
    if (expected) assert.match(expected, digestPattern);
    // With no published digest only GitHub's immutable asset ID is authoritative.
    // Never trust an old cache entry (or the mutable tag URL) in this case.
    const byId = plan.provider === 'soil' && !plan.digest;
    const reusable = !byId || !!expected;
    const file = join(cache, cacheKey(plan) + '.7z');
    const path = archive || (reusable && existsSync(file) ? file : '');
    let bytes;
    if (path) {
        assert(reusable, 'An offline archive requires an upstream or historical digest');
        const stat = lstatSync(path);
        assert(stat.isFile() && stat.size === plan.size, 'Invalid SDK cache/archive');
        bytes = readFileSync(path);
    } else {
        bytes = await get(byId ? api(plan.repo) + '/releases/assets/' + plan.assetId : plan.url, maxArchive);
    }
    const archiveSha256 = verifyArchive(plan, bytes, expected);
    if (reusable && !path) {
        mkdirSync(cache, { recursive: true });
        writeFileSync(file, bytes, { flag: 'wx' });
    }
    return { bytes, archiveSha256, from: archive ? 'archive' : path ? 'cache' : 'download' };
}

const snapshotName = 'af-sdk.json';
function run(tool, args) {
    return execFileSync(tool, args, { encoding:'utf8', stdio:['ignore','pipe','inherit'], timeout:120000 });
}

export function checkListing(listing) {
    const names = new Set(), dlls = [];
    let total = 0;
    for (const item of listing.trim().split(/\r?\n\r?\n/)) {
        const lines = item.split(/\r?\n/);
        const path = lines[0].match(/^Path = (.+)$/)?.[1];
        assert(path && /^[-\w. /\\+()]+$/.test(path) &&
            path.split(/[\\/]/).every(part => part && !part.endsWith('.') && !part.endsWith(' ')),
            'Unsafe SDK path');
        assert(!names.has(path.toLowerCase()), 'Duplicate SDK member');
        names.add(path.toLowerCase());
        assert(lines.filter(s => s.startsWith('Path = ')).length === 1 && lines.includes('Encrypted = -') &&
            !/^(?:Symbolic Link|Hard Link|Alternate Stream) = |^Attributes = .*?(?:L|l[rw-]{9})/m.test(item),
            'Linked, encrypted or invalid SDK member');
        const size = Number(item.match(/^Size = (\d+)\r?$/m)?.[1]);
        total += size;
        assert(total <= 1024 ** 3 && names.size <= 10000, 'Unexpected SDK expansion');
        if (/^[\w.+-]+\.dll$/i.test(path)) {
            assert(size > 0 && !/^(?:con|prn|aux|nul|com\d|lpt\d)\./i.test(path), 'Invalid SDK DLL');
            dlls.push(path);
        }
    }
    for (const name of sdkFiles) assert(dlls.includes(name), 'Missing SDK dependency: ' + name);
    return dlls;
}

export function inspectHost(directory, config) {
    const versions = JSON.parse(run('pwsh', ['-NoProfile','-File',join(here,'host.ps1'),directory,
        ...sdkFiles.filter(name => name !== 'cimgui.dll')]));
    const files = {};
    const all = readdirSync(directory).filter(n => /\.dll$/i.test(n)).sort();
    for (const name of all) {
        const file = join(directory, name);
        const stat = lstatSync(file);
        assert(stat.isFile() && stat.size > 0, 'Invalid host input: ' + name);
        files[name] = sha256(readFileSync(file));
    }
    const host = { versions, files: Object.fromEntries(sdkFiles.map(name => [name,files[name]])),
        dllSetSha256: sha256(JSON.stringify(files)) };
    verifyHost(config, host);
    return host;
}

export function verifyHost(config, host, references, requireDefault = false) {
    const { versions, files, dllSetSha256, plan, archiveSha256 } = host;
    assert.deepEqual(Object.keys(files).sort(), [...sdkFiles].sort());
    assert.deepEqual(Object.keys(versions).sort(), sdkFiles.filter(n => n !== 'cimgui.dll').sort());
    for (const value of Object.values(files)) assert.match(value, digestPattern);
    assert.match(dllSetSha256, digestPattern);
    for (const [name,version] of Object.entries(versions)) {
        assert.match(version, versionPattern);
        const key = name.slice(0,-4);
        if (references && Object.hasOwn(references,key)) assert.equal(version, references[key], 'Wrong reference: ' + key);
    }
    const level = Number(versions['Dalamud.dll'].split('.')[0]);
    assert.equal(level, config.api, 'Unsupported Dalamud API ' + level + '; AF targets API ' + config.api);
    if (requireDefault) assert.equal(plan?.provider, config.default, 'Only the default resolved SDK may be published');
    if (plan) {
        verifyPlan(config,plan);
        assert.match(archiveSha256, digestPattern);
        if (plan.digest) assert.equal(archiveSha256, plan.digest, 'Recorded archive digest mismatch');
        if (plan.version) assert.equal(versions['Dalamud.dll'], plan.version, 'Wrong OtterCorp version');
    }
    assert.deepEqual(host, {versions, files, dllSetSha256, ...(plan ? {plan,archiveSha256} : {})});
}

export function buildHost(directory, config) {
    const file = join(directory,snapshotName);
    const actual = inspectHost(directory,config);
    if (!existsSync(file)) {
        assert(process.env.GITHUB_ACTIONS !== 'true', 'Missing resolved SDK snapshot on CI');
        return actual;
    }
    const saved = json(readFileSync(file));
    assert(saved.plan, 'Missing SDK origin');
    verifyHost(config,saved);
    assert.deepEqual(saved, { ...actual, plan:saved.plan, archiveSha256:saved.archiveSha256 }, 'SDK changed after preparation');
    return saved;
}

const save = (file,value) => writeFileSync(file, JSON.stringify(value,null,2) + '\n', {flag:'wx'});
async function prepare(config, plan, destination, cache, archive, expected) {
    assert(!existsSync(destination), 'Choose a new SDK directory');
    const { bytes, archiveSha256, from } = await acquire(config,plan,cache,archive,expected);
    mkdirSync(destination);
    const path = join(destination,'archive.7z');
    writeFileSync(path,bytes,{flag:'wx'});
    try {
        const dlls = checkListing(run('7z.exe',['l','-t7z','-slt','-ba','-p-','--',path]));
        run('7z.exe',['t','-t7z','-p-','--',path]);
        // Extract only explicit root DLLs, including transitive native test inputs.
        run('7z.exe',['e','-t7z','-spd','-p-','-y','-o' + destination,'--',path,...dlls]);
        assert.deepEqual(readdirSync(destination).sort(), [...dlls,'archive.7z'].sort());
    } finally { unlinkSync(path); }
    const host = { ...inspectHost(destination,config), plan, archiveSha256 };
    verifyHost(config,host);
    save(join(destination,snapshotName),host);
    console.log(plan.provider,plan.tag || plan.commit,from,archiveSha256,'Dalamud',host.versions['Dalamud.dll']);
}

if (import.meta.main) {
    const [mode,dir,provider,revision,cache,archive,expected] = process.argv.slice(2);
    const config = json(readFileSync(join(here,'cn.json')));
    const dest = resolve(dir);
    const planFile = dest + '.plan.json';
    assert(['resolve','prepare','all'].includes(mode) && !existsSync(dest), 'Choose a new SDK directory');
    if (mode !== 'prepare') mkdirSync(resolve(dest,'..'), {recursive:true});
    const plan = mode === 'prepare' ? json(readFileSync(planFile)) :
        await resolveHost(config,provider || config.default,revision);
    if (mode !== 'prepare') {
        save(planFile,plan);
        console.log('Resolved SDK:',plan.provider,plan.tag || plan.commit,plan.url);
        if (mode === 'resolve' && process.env.GITHUB_OUTPUT) {
            appendFileSync(process.env.GITHUB_OUTPUT,'key=' + cacheKey(plan) + '\n');
        }
    }
    if (mode !== 'resolve') await prepare(config,plan,dest,cache,archive,expected);
}
