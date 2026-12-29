import assert from 'node:assert/strict';
import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { assets, assetUrl, compare, commitPattern, dist, icon, normalized, parse, rawUrl, repo,
    sha, sourcePaths, tagPattern, text, verifyBundle, version, zip } from './contract.mjs';
import { path, publishedAt } from './index.mjs';

async function bytes(response, limit) {
    assert(Number(response.headers.get('content-length')) <= limit, 'Oversized download');
    const chunks = [];
    let length = 0;
    for await (const chunk of response.body) {
        length += chunk.length;
        assert(length <= limit, 'Oversized download');
        chunks.push(chunk);
    }
    return Buffer.concat(chunks);
}

// Artifact and Raw requests deliberately have no credentials. Do not log
// redirect destinations (temporary signed URLs) or API error response bodies.
export async function download(url) {
    const response = await fetch(url, { signal: AbortSignal.timeout(120000) });
    if (!response.ok) throw new Error('Public download unavailable: HTTP ' + response.status);
    return bytes(response, 32 * 1024 * 1024);
}

export function api(repository, token) {
    assert([repo,dist].includes(repository));
    return async (endpoint, method = 'GET', data, optional = false) => {
        const binary = Buffer.isBuffer(data);
        const host = binary ? 'uploads.github.com' : 'api.github.com';
        const headers = { Accept: 'application/vnd.github+json', 'X-GitHub-Api-Version': '2022-11-28' };
        if (token) headers.Authorization = 'Bearer ' + token;
        if (data) headers['Content-Type'] = binary ? 'application/octet-stream' : 'application/json';
        const result = await fetch('https://' + host + '/repos/' + repository + endpoint, {
            method, headers, redirect: 'error', signal: AbortSignal.timeout(120000),
            body: binary ? data : JSON.stringify(data)
        });
        if (optional && result.status === 404) return null;
        if (!result.ok) {
            throw Object.assign(new Error(repository + ' ' + method + ' HTTP ' + result.status +
                ' (check access, branch policy, rate limit or conflicting changes)'), { status: result.status });
        }
        return result.json();
    };
}

async function* pages(request, endpoint) {
    for (let page = 1; ; page++) {
        const rows = await request(endpoint + (endpoint.includes('?') ? '&' : '?') + 'per_page=100&page=' + page);
        assert(Array.isArray(rows));
        yield* rows;
        if (rows.length < 100) return;
    }
}

export async function trustedHead(request, commit) {
    assert(commitPattern.test(commit));
    const info = await request('');
    assert(info.full_name === repo && !info.private && info.default_branch === 'main', 'Expected public AF main');
    assert.equal((await request('/branches/main')).commit.sha, commit, 'Run from the current main SHA');
}

// Only a new preview may use the current (not yet completed) workflow.
// For promotion, bind the immutable upload to a successful default build on this main SHA.
export async function candidate(request, env) {
    const id = env.AF_CANDIDATE_ID || env.AF_BUILT_ID;
    const validId = value => /^[1-9]\d*$/.test(value) && Number.isSafeInteger(Number(value));
    assert(validId(id), 'Specify one candidate_id (Actions artifact ID, not run ID)');
    if (!env.AF_CANDIDATE_ID) {
        assert(env.AF_PUBLISH === 'false' && validId(env.GITHUB_RUN_ID), 'Publication requires an existing candidate_id');
        return { id, runId: env.GITHUB_RUN_ID };
    }
    const artifact = await request('/actions/artifacts/' + id);
    const origin = artifact.workflow_run;
    assert(String(artifact.id) === id && artifact.expired === false && validId(origin?.id), 'Invalid or expired artifact');
    const run = await request('/actions/runs/' + origin.id);
    const push = run.path === '.github/workflows/ci.yml' && run.event === 'push';
    const preview = run.path === '.github/workflows/release.yml' && run.event === 'workflow_dispatch';
    assert(run.id === origin.id && (push || preview) && run.status === 'completed' && run.conclusion === 'success' &&
        run.repository.full_name === repo && run.head_repository?.full_name === repo &&
        run.head_branch === 'main' && run.head_sha === env.GITHUB_SHA && origin.head_sha === run.head_sha &&
        artifact.name === 'af-' + run.head_sha + '-' + run.run_attempt,
        'Expected a successful main push or Release CN preview for this commit and attempt');
    return { id, runId: String(run.id) };
}

async function tagCommit(request, tag, optional = false) {
    assert(tagPattern.test(tag));
    const ref = await request('/git/ref/tags/' + tag, 'GET', undefined, optional);
    if (!ref && optional) return null;
    assert.equal(ref.ref, 'refs/tags/' + tag);
    let target = ref.object;
    if (target.type === 'tag') target = (await request('/git/tags/' + target.sha)).object;
    assert(target.type === 'commit' && commitPattern.test(target.sha), 'Not a commit tag');
    return target.sha;
}

function releaseIdentity(release, facts) {
    assert.equal(release.tag_name, facts.v.tag);
    assert.equal(release.target_commitish, facts.commit, 'Unexpected release source');
    assert.equal(release.prerelease, false);
    assert.equal(normalized(release.body), facts.body, 'Unexpected Release Notes');
    assert(Number.isSafeInteger(release.id) && release.id > 0);
}

function checkAssets(release, tag, localDir, partial = false) {
    const uploaded = new Set();
    for (const item of release.assets) {
        const name = item.name;
        assert(assets.includes(name) && !uploaded.has(name) && item.state === 'uploaded', 'Unexpected asset or state');
        assert.match(item.digest, /^sha256:[0-9a-f]{64}$/);
        if (localDir) {
            const local = readFileSync(join(localDir,name));
            assert.equal(item.digest, 'sha256:' + sha(local), 'Different asset, will not overwrite');
            assert.equal(item.size, local.length);
        }
        if (!release.draft) assert.equal(item.browser_download_url, assetUrl(tag, name));
        uploaded.add(name);
    }
    if (!partial) assert.equal(uploaded.size, assets.length, 'Incomplete release');
    return uploaded;
}

export async function preflight(request, facts, dir) {
    const { v, commit } = facts;
    await trustedHead(request, commit);
    const pinned = await tagCommit(request, v.tag, true);
    if (pinned) assert.equal(pinned, commit, 'Tag points to another commit');
    let existing;
    for await (const release of pages(request, '/releases')) {
        if (release.tag_name === v.tag) {
            assert(!existing, 'Multiple releases for tag');
            releaseIdentity(release, facts);
            checkAssets(release, v.tag, dir, release.draft);
            if (!release.draft) {
                assert.equal(pinned, commit);
                publishedAt(release.published_at);
            }
            existing = release;
        } else if (!release.draft && !release.prerelease) {
            assert(tagPattern.test(release.tag_name), 'Review unknown stable version scheme');
            assert(compare(v.assembly, version(release.tag_name.slice(1)).assembly) > 0, 'Release downgrade');
        }
    }
    return existing;
}

export async function publish(request, facts, dir) {
    const tag = facts.v.tag;
    let release = await preflight(request, facts, dir);
    if (!release) {
        release = await request('/releases','POST', { tag_name: tag, target_commitish: facts.commit,
            name: tag, body: facts.body, draft: true, prerelease: false });
        assert.equal(release.draft, true);
    }
    releaseIdentity(release, facts);
    if (release.draft) {
        const have = checkAssets(release, tag, dir, true);
        const endpoint = '/releases/' + release.id;
        for (const name of assets) {
            if (!have.has(name)) {
                await request(endpoint + '/assets?name=' + name, 'POST', readFileSync(join(dir,name)));
            }
        }
        const verified = await preflight(request, facts, dir);
        assert(verified?.draft && verified.id === release.id, 'Draft changed');
        checkAssets(verified, tag, dir);
        release = await request(endpoint, 'PATCH', { draft: false });
    }
    releaseIdentity(release, facts);
    assert.equal(release.draft, false);
    checkAssets(release, tag, dir);
    publishedAt(release.published_at);
    assert.equal(await tagCommit(request, tag), facts.commit, 'Wrong public tag; stop before sync');
    return tag;
}

// Never execute code from the selected release. Only read its manifest,
// host profile, notes and assets. No MSBuild or local main version lookup.
export async function publicFacts(request, tag, get = download) {
    assert(typeof tag === 'string' && tagPattern.test(tag), 'Expected stable tag');
    const commit = await tagCommit(request, tag);
    const release = await request('/releases/tags/' + tag);
    assert(release.draft === false && release.prerelease === false && release.tag_name === tag, 'Not a public stable release');
    assert.equal(release.target_commitish, commit, 'Tag moved');
    publishedAt(release.published_at);
    checkAssets(release, tag);
    const dir = mkdtempSync(join(tmpdir(),'af-public-'));
    for (const item of release.assets) {
        const content = await get(item.browser_download_url);
        assert.equal(item.size, content.length);
        assert.equal(item.digest, 'sha256:' + sha(content), 'Corrupt public asset');
        writeFileSync(join(dir,item.name), content, {flag:'wx'});
    }
    const source = {};
    for (const [key, file] of Object.entries(sourcePaths)) {
        const value = text(await get(rawUrl(commit, file)));
        source[key] = key === 'changelog' ? value : parse(value);
    }
    const facts = verifyBundle(dir, source, commit, tag);
    releaseIdentity(release, facts);
    const iconHash = sha(await get(rawUrl(commit, icon)));
    assert.equal(iconHash, facts.iconHash, 'Published icon differs from ZIP');
    assert.equal(await tagCommit(request,tag), commit, 'Tag moved during verification');
    return { ...facts, published: release.published_at, iconVerified: true,
        url: release.assets.find(a => a.name === zip).browser_download_url };
}

export function distribution(request) {
    const endpoint = '/contents/' + path;
    return {
        async read() {
            const info = await request('');
            assert(info.full_name === dist && info.default_branch === 'main' && !info.private);
            const file = await request(endpoint + '?ref=main');
            assert(file.type === 'file' && file.path === path && file.encoding === 'base64' && commitPattern.test(file.sha));
            const data = Buffer.from(file.content, 'base64');
            assert(data.length === file.size && data.length > 0 && !data.includes(0), 'Invalid index');
            const source = text(data);
            assert(Buffer.from(source).equals(data), 'Expected UTF-8 without BOM');
            return { sha: file.sha, source };
        },
        async hasProof(message) {
            for await (const item of pages(request, '/commits?sha=main&path=' + path)) {
                const body = normalized(item.commit.message);
                if (body.startsWith('chore(cn): update Aetherfolio to ')) return body === message;
            }
            return false;
        },
        async commit(blob, content, message) {
            const result = await request(endpoint, 'PUT', { message, branch:'main', sha:blob,
                content:Buffer.from(content,'utf8').toString('base64') });
            assert.equal(result.content.path, path);

            return result.commit.sha;
        }
    };
}
