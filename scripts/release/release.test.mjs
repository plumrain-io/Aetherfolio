import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, readFileSync, writeFileSync, copyFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { spawnSync } from 'node:child_process';
import { assetUrl, assets, compare, dist, icon, inspect, localSource, notes, parse, rawUrl, read,
    record, repo, root, sha, sourcePaths, validatePackage, verifyBundle, version, zip } from './contract.mjs';
import { candidate, distribution, publicFacts, publish } from './github.mjs';
import { entry, path, provenance, sync, upsert } from './index.mjs';

const source = localSource();
const dir = resolve(process.env.AF_BUNDLE || 'artifacts/candidate');
const bundle = mkdtempSync(join(tmpdir(),'af-test-'));
const commit = 'a'.repeat(40);
const other = 'b'.repeat(40);
const published = '2025-01-02T03:04:05Z'; // simulated release only
const report = parse(read(join(dir,record)));
const v = version(report.product);
const { tag } = v;
for (const file of assets) copyFileSync(join(dir,file), join(bundle,file));
const details = inspect(bundle);
// A local path or an alternate provider is never eligible for real publication.
// Use an explicit synthetic default release only inside the offline GitHub mock.
const simulated = structuredClone(report);
if (report.host.plan?.provider !== source.profile.default) {
    writeFileSync(join(bundle,record),JSON.stringify({...report,commit}));
    assert.throws(() => verifyBundle(bundle, source, commit, tag, details), /default resolved SDK/);
    const repo = source.profile.sources.soil.repo;
    const digest = 'c'.repeat(64);
    simulated.host.archiveSha256 = digest;
    simulated.host.plan = {provider:'soil',repo,tag:'fixture',releaseId:1,assetId:2,size:1,digest,
        url:'https://github.com/' + repo + '/releases/download/fixture/latest.7z'};
}
writeFileSync(join(bundle,record),JSON.stringify({...simulated,commit}));
const facts = { ...verifyBundle(bundle, source, commit, tag, details),
    published, url:assetUrl(tag,zip), iconVerified:true };
const target = entry(facts);
const existing = upsert('[]',facts);
const previous = { ...target, AssemblyVersion:'0.0.0.0', IsHide:true, AdminNote:'keep', ImageUrls:['obsolete'] };
const before = JSON.stringify([{InternalName:'One', custom:['{','"}']},previous,{InternalName:'Two',value:3}],null,2) + '\n';

test('release proof rejects a stale SDK version, wrong archive, absent source or changed provider', () => {
    const temp = mkdtempSync(join(tmpdir(),'af-proof-'));
    for (const change of [
        h => { h.versions['Dalamud.dll'] = source.profile.api + '.65535.65535.65535'; },
        h => { h.plan.digest = '0'.repeat(64); h.archiveSha256 = '1'.repeat(64); },
        h => { delete h.plan; },
        h => { h.plan.provider = 'other'; }
    ]) {
        const altered = structuredClone(simulated);
        change(altered.host);
        writeFileSync(join(temp,record),JSON.stringify({...altered,commit}));
        assert.throws(() => verifyBundle(temp,source,commit,tag,details), /reference|digest|default resolved/);
    }
});
test('product, assembly and tag reject noncanonical versions', () => {
    assert.deepEqual(version('2.10.0'), {product:'2.10.0', tag:'v2.10.0', assembly:'2.10.0.0'});
    for (const val of [undefined,null,1,'','1.0','1.02.3','1.0.0.0','1.0.0-rc','65535.0.1']) {
        assert.throws(() => version(val));
    }
    assert(compare('1.10.0.0','1.9.0.0') > 0);
});
test('one changelog section only', () => {
    const md = '## [Unreleased]\nnone\n## [1.0.0] - 2025-01-01\n### Added\none\n## [0.9.0]\nold';
    assert.equal(notes(md,'1.0.0'),'### Added\none');
    for (const bad of ['',md + '\n## [1.0.0]\ntwo','## [1.0.0]\n']) assert.throws(() => notes(bad,'1.0.0'));
});
test('ZIP manifest, DLL identity, reference and profile must agree', () => {
    for (const [key,value] of Object.entries({ AssemblyVersion:'1.2.3.4', InternalName:'Other', Name:'', DalamudApiLevel:0,
        Tags:'tags', LoadSync:1, Extra:'not for upload' })) {
        assert.throws(() => validatePackage({...details,manifest:JSON.stringify({...facts.manifest,[key]:value})},
            v,source.manifest,source.profile));
    }
    for (const change of [{name:'Other'},{version:'0.0.0.0'},{references:{Dalamud:'1.0.0.0', 'Aetherfolio.Core':details.assemblies['Aetherfolio.Core.dll'].version}}]) {
        const broken = structuredClone(details);
        Object.assign(broken.assemblies['Aetherfolio.dll'],change);
        assert.throws(() => validatePackage(broken,v,source.manifest,source.profile));
    }
});

const original = readFileSync(join(dir,zip));
function renamed(from,to) {
    assert.equal(from.length,to.length);
    const result = Buffer.from(original);
    for (const pos of [result.indexOf(from),result.lastIndexOf(from)]) {
        assert(pos >= 0);
        result.write(to,pos);
    }
    return result;
}
for (const [label, mutate] of Object.entries({
    truncated: () => original.subarray(0,200),
    corrupt: () => { const b = Buffer.from(original); b[4500] ^= 0x80; return b; },
    traversal: () => renamed('LICENSE','../file'),
    absolute: () => renamed('LICENSE','C:/file'),
    unapproved: () => renamed('LICENSE','bad.png'),
    duplicate: () => renamed('Aetherfolio.dll','images/icon.png'),
    missing: () => renamed('Aetherfolio.dll','HostRuntime.dll')
})) {
    test('real ZIP rejected: ' + label, () => {
        const bad = mkdtempSync(join(tmpdir(), 'af-bad-'));
        writeFileSync(join(bad,zip),mutate());
        const result = spawnSync('pwsh',['-NoProfile','-File','scripts/release/package.ps1','check',bad],{cwd:root});
        assert.equal(result.status,1);
        if (label === 'truncated') assert.match(result.stderr.toString(),/ZIP directory missing/);
        else if (label === 'corrupt') assert.match(result.stderr.toString(),/ZIP|Invalid|corrupt|archive|data|identity|entry|stream|文件|压缩|数据|条目/i);
        else assert.match(result.stderr.toString(),/Illegal ZIP member/);
    });
}

test('empty list, fixed Unix seconds and unchanged bytes', () => {
    assert.deepEqual(parse(existing),[target]);
    assert.equal(target.LastUpdate,1735787045);
    assert.equal(upsert(existing,facts),existing);
    assert(!('DownloadCount' in target) && !('DownloadLinkTesting' in target));
    assert(!('IconUrl' in entry({...facts,iconVerified:false})));
});
test('only one AF row changes; keep IsHide, order, unknown extensions and other bytes', () => {
    const result = upsert(before,facts);
    const [a,b,c] = parse(result);
    assert.deepEqual([a,c],parse(before).filter(x => x.InternalName !== 'Aetherfolio'));
    assert.deepEqual(b,{...target,IsHide:true,AdminNote:'keep'});
    assert.equal(upsert(result,facts),result);
    assert(upsert('[{"InternalName":"Other","n":123456789012345678901}]',facts).includes('123456789012345678901'));
    assert(!upsert(before,{...facts,iconVerified:false}).includes('IconUrl'));
});
test('invalid, ambiguous, downgraded and altered rows stop', () => {
    for (const bad of ['','{}','[','null','[null]','[1]','[{}]','[{"InternalName":"aetherfolio"}]',
        '[{"InternalName":"X","Internal\\u004eame":"Y"}]', '[{"InternalName":"X"},{"InternalName":"x"}]',
        JSON.stringify([target,target]), ...[{IsHide:'false'},{TestingAssemblyVersion:'1'},{IsTestingExclusive:true},
            {AssemblyVersion:1},{AssemblyVersion:'65535.0.0.0'},{DownloadLinkInstall:'other'},{LastUpdate:0},
            {Description:'changed'},{assemblyversion:'1.2.3.4'}].map(change=>JSON.stringify([{...target,...change}]))]) {
        assert.throws(() => upsert(bad,facts));
    }
});
test('reject placeholders and wrong types', () => {
    for (const change of [{published:0},{published:'1970-01-01T00:00:00Z'},{published:'2025-02-30T00:00:00Z'},
        {url:'https://example.org/latest.zip'},{url:facts.url.replace('/download/','/latest/download/')},
        {manifest:{...facts.manifest,DalamudApiLevel:'15'}},{hash:'bad'}]) assert.throws(() => entry({...facts,...change}));
});

test('promotion only accepts the selected artifact from a successful default build of this main SHA', async () => {
    const env = { GITHUB_SHA:commit, GITHUB_RUN_ID:'43', AF_CANDIDATE_ID:'17', AF_PUBLISH:'true' };
    const artifact = {id:17, expired:false, name:'af-' + commit + '-1', workflow_run:{id:42,head_sha:commit}};
    const run = {id:42, status:'completed', conclusion:'success', event:'push', path:'.github/workflows/ci.yml',
        head_sha:commit, head_branch:'main', run_attempt:1, repository:{full_name:repo}, head_repository:{full_name:repo}};
    const request = async route => {
        if (route === '/actions/artifacts/17') return artifact;
        assert.equal(route, '/actions/runs/42');
        return run;
    };
    const selected = {id:'17',runId:'42'};
    assert.deepEqual(await candidate(request,env),selected);
    for (const change of [{event:'pull_request'},{event:'workflow_dispatch'},{head_branch:'work'},
        {head_repository:{full_name:'fork/AF'}},{head_sha:other},{run_attempt:2},{status:'in_progress'},
        {conclusion:'failure'},{path:'.github/workflows/other.yml'}]) {
        await assert.rejects(candidate(route => route === '/actions/runs/42' ? {...run,...change} : request(route),env));
    }
    run.event = 'workflow_dispatch';
    run.path = '.github/workflows/release.yml';
    assert.deepEqual(await candidate(request,env),selected);
    for (const change of [{id:18},{expired:true},{workflow_run:{id:42,head_sha:other}},{name:'unrelated'}]) {
        await assert.rejects(candidate(route => route === '/actions/artifacts/17' ? {...artifact,...change} : request(route),env));
    }
});
test('only a non-publishing preview can use a fresh upload; never fall back on missing or invalid ID', async () => {
    const env = {GITHUB_RUN_ID:'43', AF_BUILT_ID:'18', AF_PUBLISH:'false'};
    const none = () => assert.fail('No remote lookup expected');
    assert.deepEqual(await candidate(none,env),{id:'18',runId:'43'});
    await assert.rejects(candidate(none,{...env,AF_PUBLISH:'true'}),/existing candidate_id/);
    for (const id of ['','0','17,18',' 17','1e2','9007199254740993']) {
        await assert.rejects(candidate(none,{AF_PUBLISH:'true',AF_CANDIDATE_ID:id}),/Specify one candidate_id/);
    }
    await assert.rejects(candidate(() => { throw new Error('404'); }, {...env,AF_CANDIDATE_ID:'17'}),/404/);
});

function mockRelease() {
    const state = {writes:[], data:new Map(), failUpload:false, tagCommit:null, release:null};
    state.request = async (route, method='GET', body) => {
        if (method !== 'GET') state.writes.push(method + ' ' + route);
        if (route === '') return {full_name:repo,private:false,default_branch:'main'};
        if (route === '/branches/main') return {commit:{sha:commit}};
        if (route === '/git/ref/tags/' + tag) return state.tagCommit && {ref:'refs/tags/' + tag,object:{type:'commit',sha:state.tagCommit}};
        if (route.startsWith('/releases?')) return state.release ? [state.release] : [];
        if (route === '/releases' && method === 'POST') {
            assert(!state.release && body.draft);
            return state.release = {...body,id:1,assets:[]};
        }
        if (route.startsWith('/releases/1/assets?name=') && method === 'POST') {
            const name = route.split('=')[1];
            assert(state.release.draft && !state.data.has(name));
            if (state.failUpload && name === record) throw new Error('Interrupted upload');
            state.data.set(name,body);
            state.release.assets.push({name,state:'uploaded',size:body.length,digest:'sha256:' + sha(body),
                browser_download_url:assetUrl(tag,name)});
            return {};
        }
        if (route === '/releases/1' && method === 'PATCH') {
            assert(state.release.draft && state.data.size === assets.length);
            state.tagCommit = commit;
            return Object.assign(state.release,body,{published_at:published});
        }
        if (route === '/releases/tags/' + tag) return state.release;
        assert.fail('Unexpected route ' + route);
    };
    state.get = async url => {
        for (const name of assets) if (url === assetUrl(tag,name)) return state.data.get(name);
        for (const file of [icon,...Object.values(sourcePaths)]) {
            if (url === rawUrl(commit,file)) return readFileSync(join(root,file));
        }
        assert.fail('Unexpected public URL');
    };
    return state;
}
test('draft resumes without overwriting; stable replay and conflict handling', async () => {
    const hub = mockRelease();
    hub.failUpload = true;
    await assert.rejects(publish(hub.request,facts,bundle),/Interrupted/);
    assert(hub.release.draft && !hub.tagCommit && !hub.writes.some(w => w.startsWith('PATCH')));
    hub.failUpload = false;
    await publish(hub.request,facts,bundle);
    const count = hub.writes.length;
    await publish(hub.request,facts,bundle);
    hub.tagCommit = other;
    await assert.rejects(publish(hub.request,facts,bundle),/another commit/);
    await assert.rejects(publicFacts(hub.request,tag,hub.get),/Tag moved/);
    hub.tagCommit = commit;
    hub.release.assets[0].digest = 'sha256:' + 'c'.repeat(64);
    await assert.rejects(publish(hub.request,facts,bundle),/Different asset/);
    await assert.rejects(publicFacts(hub.request,tag,hub.get),/Corrupt/);
    assert.equal(hub.writes.length,count);
});
test('preflight rejects newer stable, draft or prerelease never enters index', async () => {
    const hub = mockRelease();
    hub.release = {tag_name:'v65534.0.0',draft:false,prerelease:false};
    await assert.rejects(publish(hub.request,facts,bundle),/downgrade/);
    hub.tagCommit = commit;
    for (const draft of [true,false]) {
        hub.release = {tag_name:tag,draft,prerelease:!draft};
        await assert.rejects(publicFacts(hub.request,tag,hub.get),/stable/);
    }
    assert.equal(hub.writes.length,0);
});
test('release succeeds, sync fails, standalone recovery retries on conflict; no republish', async () => {
    const hub = mockRelease();
    await publish(hub.request,facts,bundle);
    const count = hub.writes.length;
    let base = '[]', current = commit, writes = 0, message;
    const store = distribution(async (route,method='GET',data) => {
        if (!route) return {full_name:dist,default_branch:'main',private:false};
        if (route.startsWith('/commits?')) return [{commit:{message}}];
        if (method === 'GET') {
            assert.equal(route,'/contents/' + path + '?ref=main');
            return {path,type:'file',encoding:'base64',size:Buffer.byteLength(base),sha:current,content:Buffer.from(base).toString('base64')};
        }
        assert.equal(route,'/contents/' + path);
        assert.equal(method,'PUT');
        assert.equal(data.branch,'main');
        assert.equal(data.sha,current);
        writes++;
        if (writes === 1) throw Object.assign(new Error('approval'),{status:403});
        if (writes === 2) {
            base = '[{"InternalName":"Concurrent","value":2}]';
            current = other;
            throw Object.assign(new Error('conflict'),{status:409});
        }
        base = Buffer.from(data.content,'base64').toString();
        message = data.message;
        return {content:{path},commit:{sha:other}};
    });
    assert.equal((await sync(store,facts)).state,'preview');
    assert.equal(writes,0);
    await assert.rejects(sync(store,facts,true),/approval/);
    const recovered = await publicFacts(hub.request,tag,hub.get);
    assert.deepEqual(recovered,facts);
    assert.equal((await sync(store,recovered,true)).state,'committed');
    assert.deepEqual(parse(base),[{InternalName:'Concurrent',value:2},target]);
    assert.equal(message,provenance(facts));
    assert.equal((await sync(store,recovered,true)).state,'unchanged');
    await assert.rejects(sync(store,{...recovered,hash:'d'.repeat(64)},true),/matching distribution/);
    assert.equal(writes,3);
    assert.equal(count,hub.writes.length);
});
test('persistent write conflict bounded at three independent reads', async () => {
    let reads = 0;
    await assert.rejects(sync({read:async()=>{reads++;return {source:'[]'};},
        commit:async()=>{throw Object.assign(new Error('conflict'),{status:409});}},facts,true));
    assert.equal(reads,3);
});
test('malformed older entries and unproven same-version replays stop', async () => {
    for (const change of [{LastUpdate:0},{Name: []},{DalamudApiLevel:'15'},{Tags:[true]},{MinimumDalamudVersion:'2.0.0.0'}]) {
        assert.throws(() => upsert(JSON.stringify([{...previous,...change}]),facts));
    }
    await assert.rejects(sync({read:async()=>({source:existing}),hasProof:async()=>false},facts,true),/matching distribution/);
});
test('local invocation cannot perform a dispatch or rewrite the version', () => {
    const env = {...process.env, GITHUB_ACTIONS:'false'};
    for (const mode of ['sync','publish']) {
        const result = spawnSync(process.execPath,['scripts/release/cli.mjs',mode],{cwd:root,env});
        assert.equal(result.status,1);
        assert.match(result.stderr.toString(),/explicit dispatch/);
    }
    const result = spawnSync('pwsh',['-NoProfile','-File','scripts/release/manifest.ps1','-AssemblyPath','none',
        '-ProductVersion','1.0.0-rc','-HostDirectory','none'],{cwd:root});
    assert.equal(result.status,1);
    assert.match(result.stderr.toString(),/single explicit project Version/);
});
test('CI and preview are not publication; secrets scoped to sync', () => {
    const ci = read('.github/workflows/ci.yml');
    const release = read('.github/workflows/release.yml');
    const retry = read('.github/workflows/sync-repository.yml');
    assert.doesNotMatch(ci,/contents: write|pull_request_target|secrets\.|cli\.mjs (sync|publish)/);
    assert.match(release,/default: false/);
    assert.match(release,/!inputs\.publish && inputs\.candidate_id == ''/);
    assert.doesNotMatch(ci,/overwrite: true/);
    assert.match(release,/artifact-ids: \$\{\{ needs\.preflight\.outputs\.artifact_id/);
    assert.match(release,/AF_RECORD_SHA: \$\{\{ needs\.preflight\.outputs\.record_sha/);
    assert.match(release,/needs: preflight/);
    assert.match(release,/needs\.publish\.result == 'success'/);
    assert.doesNotMatch(retry,/contents: write|cli\.mjs (build|publish)/);
    assert.match(retry,/inputs.apply && secrets.DALAMUD_REPO_TOKEN/);
    for (const file of [release,retry]) assert.match(file,/github\.ref == 'refs\/heads\/main'/);
});
