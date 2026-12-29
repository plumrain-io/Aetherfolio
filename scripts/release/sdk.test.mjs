import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { localSource, read, sha } from './contract.mjs';
import { acquire, cacheKey, checkListing, download, resolveHost, verifyArchive, verifyHost } from './sdk.mjs';

const config = localSource().profile;
const serialize = data => Buffer.from(JSON.stringify(data));
const temp = () => mkdtempSync(join(tmpdir(),'af-sdk-test-'));
const archive = Buffer.from('377abcaf271c010203','hex');
const changed = Buffer.from('377abcaf271c010204','hex');
const repo = config.sources.soil.repo;
const base = 'https://api.github.com/repos/' + repo;
const unavailable = async () => { throw new Error('unavailable'); };
function soil(tag, bytes = archive, id = 7) {
    return { draft:false, prerelease:false, id, tag_name:tag, assets:[
        { name:'latest.7z', state:'uploaded', size:bytes.length, id:id+10, digest:'sha256:' + sha(bytes),
            browser_download_url:'https://github.com/' + repo + '/releases/download/' + tag + '/latest.7z' }
    ] };
}
const resolveSoil = (release,tag='') => resolveHost(config,'soil',tag,async () => serialize(release));
test('stable channel resolves before cache; two runs follow changes, first snapshot never follows latest twice', async () => {
    const cache = temp();
    const original = JSON.stringify(config);
    let latest = soil('one');
    const calls = [];
    const get = async url => {
        calls.push(url);
        if (url === base + '/releases/latest') return serialize(latest);
        if (url.endsWith('/one/latest.7z')) return archive;
        if (url.endsWith('/two/latest.7z')) return changed;
        assert.fail(url);
    };
    const first = await resolveHost(config,undefined,'',get);
    latest = soil('two',changed,8);
    const second = await resolveHost(config,undefined,'',get);
    assert.notEqual(cacheKey(first),cacheKey(second));
    const use = plan => acquire(config,plan,cache,'','',get);
    assert.equal((await use(first)).archiveSha256,sha(archive));
    assert.equal((await use(first)).from,'cache');
    assert.equal((await use(second)).archiveSha256,sha(changed));
    assert.deepEqual(calls,[base+'/releases/latest',base+'/releases/latest',first.url,second.url]);
    assert.equal(JSON.stringify(config),original);
    await assert.rejects(resolveHost(config,'soil','',unavailable), /unavailable/);
    const third = await resolveSoil(soil('three'));
    await assert.rejects(acquire(config,third,cache,'','',unavailable), /unavailable/);
});
test('stable historical tag, explicit original checksum and cache corruption fail closed',async () => {
    const plan = await resolveHost(config,'soil','one',async url => {
        assert.equal(url,base+'/releases/tags/one');
        return serialize(soil('one'));
    });
    const cache = temp();
    assert.equal(verifyArchive(plan,archive,sha(archive)),sha(archive));
    assert.throws(() => verifyArchive(plan,archive,sha(changed)),/Historical/);
    writeFileSync(join(cache,cacheKey(plan)+'.7z'),changed);
    await assert.rejects(acquire(config,plan,cache,'','',unavailable),/Upstream/);
    await assert.rejects(resolveSoil(soil('different'),'one'), /stable/);
    await assert.rejects(resolveSoil(soil('one'),'../other'));
});
test('untrusted metadata and non-stable or ambiguous assets stop before download', async () => {
    const good = soil('stable');
    for (const patch of [{draft:true},{prerelease:true},{assets:[]},{assets:[...good.assets,...good.assets]}]) {
        await assert.rejects(resolveSoil({...good,...patch}));
    }
    for (const patch of [{state:'new'},{id:0},{size:0},{digest:'sha1:other'},
        {browser_download_url:'https://example.invalid/latest.7z'}]) {
        await assert.rejects(resolveSoil({...good,assets:[{...good.assets[0],...patch}]}));
    }
    const plan = await resolveSoil(good);
    await assert.rejects(acquire(config,{...plan,url:'https://example.invalid/'},temp(),'','',unavailable), /URL/);
});
test('asset without a digest is fetched by ID, never accepted on cache trust alone',async () => {
    const release = soil('stable');
    release.assets[0].digest = null;
    const plan = await resolveSoil(release);
    const cache = temp();
    writeFileSync(join(cache,cacheKey(plan)+'.7z'),changed);
    const got = await acquire(config,plan,cache,'','',async url => {
        assert.equal(url,base + '/releases/assets/17');
        return archive;
    });
    assert.equal(got.archiveSha256,sha(archive));
    assert.equal(got.from,'download');
});
test('OtterCorp version and archive use one main SHA; full revision skips main; Git blob is not SHA-256',async () => {
    const commit = 'a'.repeat(40);
    const repo = config.sources.ottercorp.repo;
    const root = 'https://raw.githubusercontent.com/' + repo + '/' + commit + '/';
    const blob = createHash('sha1').update('blob 9\0').update(archive).digest('hex');
    let latest = 0;
    const get = async url => {
        if (url.endsWith('/commits/main')) { latest++; return serialize({sha:commit}); }
        if (url === root + 'version') return serialize({AssemblyVersion:'15.0.0.1'});
        assert(url.endsWith('/contents/latest.7z?ref=' + commit));
        return serialize({type:'file',name:'latest.7z',size:archive.length,sha:blob,download_url:root+'latest.7z'});
    };
    const plan = await resolveHost(config,'ottercorp','',get);
    assert.deepEqual(await resolveHost(config,'ottercorp',commit,get),plan);
    assert.equal(latest,1);
    assert.equal(plan.url,root+'latest.7z');
    const cache = temp();
    const result = await acquire(config,plan,cache,'','',async url => { assert.equal(url,plan.url); return archive; });
    assert.equal(result.archiveSha256,sha(archive));
    assert.equal((await acquire(config,plan,cache,'','',unavailable)).from,'cache');
    assert.throws(() => verifyArchive(plan,changed),/blob/);
    await assert.rejects(resolveHost(config,'ottercorp','main',get),/full/);
});
test('network retry is bounded; permanent errors do not loop',async () => {
    let calls = 0;
    const attempt = status => download(base,100,async () => {
        calls++;
        return new Response('fixture',{status});
    },async () => {});
    await assert.rejects(attempt(503),/503/);
    assert.equal(calls,3);
    await assert.rejects(attempt(404),/404/);
    assert.equal(calls,4);
});
test('reject missing, unsafe, duplicate, encrypted or oversize archive entries', () => {
    const one = 'Path = Dalamud.dll\nSize = 1\nAttributes = A\nEncrypted = -';
    for (const raw of [one,one.replace('Dalamud','../Dalamud'),one.replace(' = A',' = L'),
        one+'\n\n'+one,one.replace(' = -',' = +'),one.replace(' = 1',' = 99999999999')]) {
        assert.throws(() => checkListing(raw));
    }
});
test('SDK contract accepts changed hashes and same API, rejects wrong major or mismatched references', () => {
    const names = ['Dalamud','Dalamud.Bindings.ImGui','FFXIVClientStructs','Lumina','Lumina.Excel',
        'InteropGenerator.Runtime','HexaGen.Runtime'];
    const versions = Object.fromEntries(names.map(name => [name+'.dll','1.0.0.0']));
    const files = Object.fromEntries([...Object.keys(versions),'cimgui.dll'].map(n => [n,sha(n)]));
    const host = { files, versions, dllSetSha256:sha('set') };
    versions['Dalamud.dll'] = config.api + '.0.1.0';
    verifyHost(config,host);
    files['Dalamud.dll'] = sha('new build');
    versions['Dalamud.dll'] = config.api + '.0.2.0';
    verifyHost(config,host);
    assert.throws(() => verifyHost(config,host,{Dalamud:config.api+'.0.1.0'}),/reference/);
    assert.throws(() => verifyHost(config,host,{},true),/default resolved/);
    versions['Dalamud.dll'] = (config.api+1) + '.0.0.0';
    assert.throws(() => verifyHost(config,host),/Unsupported Dalamud API/);
});
test('only the validation job resolves; no cache fallback, rebuild or release on failed validation', () => {
    const ci = read('.github/workflows/ci.yml');
    const release = read('.github/workflows/release.yml');
    assert.equal(ci.match(/-Mode resolve/g)?.length,1);
    assert(ci.indexOf('-Mode resolve') < ci.indexOf('actions/cache@') && ci.indexOf('actions/cache@') < ci.indexOf('-Mode prepare'));
    assert.doesNotMatch(ci,/restore-keys|continue-on-error|releases\/latest/);
    assert.match(release,/uses: \.\/\.github\/workflows\/ci.yml/);
    assert.match(release,/preflight:\s+needs: build/);
    assert.doesNotMatch(release,/prepare\.ps1|cli\.mjs build|continue-on-error/);
});
