import assert from 'node:assert/strict';

import { assetUrl, compare, commitPattern, icon, parse, rawUrl, validateManifest, version, zip } from './contract.mjs';

export const path = 'public/cn/pluginmaster.json';
const obsolete = ['IconUrl','ImageUrls'];
const unsupported = ['IsTestingExclusive','TestingAssemblyVersion','DownloadLinkTesting','TestingDalamudApiLevel',
    'TestingChangelog','TestingApplicableVersion','IsTesting','TestingVersion'];

export function publishedAt(s) {
    assert(typeof s === 'string' && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$/.test(s), 'Expected published_at');
    const ms = Date.parse(s);
    assert(ms > 0 && ms <= Date.now() && new Date(ms).toISOString() === s.replace('Z','.000Z'), 'Bad publication date');
    return ms / 1000;
}

export function entry(facts) {
    const { manifest, v, commit, hash, body, published, url, iconVerified } = facts;
    assert.deepEqual(v, version(v.product));
    assert(commitPattern.test(commit) && !/^0+$/.test(commit) && /^[a-f0-9]{64}$/.test(hash) && !/^0+$/.test(hash));
    assert.equal(url, assetUrl(v.tag, zip));
    assert(typeof body === 'string' && body.trim());
    return { ...validateManifest(manifest, v), Changelog: body, IsHide: false, IsTestingExclusive: false,
        DownloadLinkInstall: url, DownloadLinkUpdate: url, LastUpdate: publishedAt(published),
        ...(iconVerified === true ? { IconUrl: rawUrl(commit, icon) } : {}) };
}

function decode(source) {
    const list = parse(source);
    assert(Array.isArray(list), 'Missing array');
    const ids = new Set();
    for (const row of list) {
        const id = row?.InternalName;
        assert(typeof id === 'string' && id && id.trim() === id, 'Invalid identity');
        const key = id.toLowerCase();
        assert(!ids.has(key) && (key !== 'aetherfolio' || id === 'Aetherfolio'), 'Identity collision');
        ids.add(key);
    }
    return list;
}

// Locate just the top-level object spans. Never round-trip somebody else's
// numbers, whitespace, escaped strings or property order through stringify.
function spans(source) {
    const result = [];
    let start, depth = 0;
    for (const match of source.matchAll(/"(?:[^"\\]|\\.)*"|[{}]/g)) {
        if (match[0] === '{' && depth++ === 0) start = match.index;
        if (match[0] === '}' && --depth === 0) result.push([start, match.index + 1]);
    }
    return result;
}

function replace(source, index, value) {
    const bounds = spans(source);
    const nl = source.includes('\r\n') ? '\r\n' : '\n';
    const indent = source.match(/\n([ \t]+)\{/)?.[1] ?? '  ';
    const multi = source.includes('\n') || !bounds.length;
    const row = multi ? JSON.stringify(value, null, indent).replaceAll('\n', nl + indent) : JSON.stringify(value);
    if (index >= 0) {
        const [a,b] = bounds[index];
        return source.slice(0,a) + row + source.slice(b);
    }
    if (!bounds.length) return source.replace(/\[\s*\]/, () => '[' + nl + indent + row + nl + ']');
    const last = bounds.at(-1)[1];
    return source.slice(0,last) + ',' + (multi ? nl + indent : '') + row + source.slice(last);
}

export function upsert(source, facts) {
    const list = decode(source);
    const next = entry(facts);
    const index = list.findIndex(r => r.InternalName === next.InternalName);
    const old = list[index];
    let row = next;
    if (old) {
        const managed = [...Object.keys(next), ...obsolete, ...unsupported];
        if (Object.hasOwn(old,'MinimumDalamudVersion')) throw new Error('Review MinimumDalamudVersion manually');
        for (const key of Object.keys(old)) {
            assert(!managed.some(k => key.toLowerCase() === k.toLowerCase() && key !== k), 'Field case conflict');
            if (key !== 'IsTestingExclusive') {
                assert(!unsupported.includes(key) && !/^Testing/.test(key), 'Resolve testing policy manually');
            }
        }
        assert(!Object.hasOwn(old,'IsTestingExclusive') || old.IsTestingExclusive === false, 'Unsupported testing policy');
        assert(!Object.hasOwn(old,'IsHide') || typeof old.IsHide === 'boolean', 'Bad IsHide');
        for (const [key,value] of Object.entries(next)) {
            if (!Object.hasOwn(old,key)) continue;
            if (Array.isArray(value)) assert(Array.isArray(old[key]) && old[key].every(s => typeof s === 'string'));
            else assert.equal(typeof old[key], typeof value, 'Invalid existing AF field: ' + key);
        }
        for (const key of ['LastUpdate','DalamudApiLevel','LoadRequiredState']) {
            if (Object.hasOwn(old,key)) assert(Number.isSafeInteger(old[key]) && old[key] >= (key === 'LoadRequiredState' ? 0 : 1));
        }
        const order = compare(next.AssemblyVersion, old.AssemblyVersion);
        assert(order >= 0, 'Refuse downgrade');
        // Never lose precision when rewriting an extension in the AF row.
        const [a,b] = spans(source)[index];
        JSON.parse(source.slice(a,b), (k,v,ctx) => {
            if (typeof v === 'number') assert(Number.isFinite(v) &&
                (!Number.isInteger(v) || Number.isSafeInteger(v)) && String(v) === ctx.source,
                'Noncanonical numeric extension: manual review required');
            return v;
        });
        row = { ...old };
        for (const k of obsolete) delete row[k];
        Object.assign(row, next, { IsHide: old.IsHide ?? false });
        if (!order) {
            assert.deepEqual(row, old, 'Same version has different asset or metadata; review required');
            return source;
        }
        list[index] = row;
    } else list.push(row);
    const result = replace(source, index, row);
    assert.deepEqual(decode(result), list, 'Unexpected changes outside AF');
    return result;
}

export function provenance(facts) {
    return ['chore(cn): update Aetherfolio to ' + facts.v.assembly, '',
        'Release: ' + facts.v.tag, 'Source: ' + facts.commit, 'SHA256: ' + facts.hash].join('\n');
}

// Contents API performs a single-file conditional commit using the current
// blob SHA. A conflict always restarts from a fresh read, never a force push.
export async function sync(store, facts, write = false) {
    const message = provenance(facts);
    for (let attempt = 1; attempt <= 3; attempt++) {
        const base = await store.read();
        const updated = upsert(base.source, facts);
        if (updated === base.source) {
            assert(await store.hasProof(message), 'No matching distribution commit for this version/SHA/digest');
            return { state: 'unchanged' };
        }
        if (!write) return { state: 'preview', source: updated };
        try {
            const commit = await store.commit(base.sha, updated, message);
            assert(commitPattern.test(commit), 'Missing distribution commit');
            return { state: 'committed', commit };
        } catch (error) {
            if (error.status !== 409 || attempt === 3) throw error;
        }
    }
}
