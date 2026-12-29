import assert from 'node:assert/strict';
import { appendFileSync, readFileSync } from 'node:fs';
import { resolve, join } from 'node:path';
import { build, repo, dist, localSource, verifyBundle, record, read, parse, run, sha } from './contract.mjs';
import { api, candidate, distribution, preflight, publicFacts, publish, trustedHead } from './github.mjs';
import { sync } from './index.mjs';

const [mode, ...args] = process.argv.slice(2);
if (mode === 'build') {
    assert.equal(args.length,2);
    build(...args);
} else {
    const env = process.env;
    assert(env.GITHUB_ACTIONS === 'true' && env.GITHUB_REPOSITORY === repo &&
        env.GITHUB_REF === 'refs/heads/main' && env.GITHUB_EVENT_NAME === 'workflow_dispatch',
        'Requires an explicit dispatch from trusted main');
    const token = env.GH_TOKEN, cross = env.DALAMUD_REPO_TOKEN;
    delete env.GH_TOKEN;
    delete env.DALAMUD_REPO_TOKEN;
    assert(token && run('git',['rev-parse','HEAD']) === env.GITHUB_SHA);
    const request = api(repo,token);
    if (mode === 'candidate') {
        const { id, runId } = await candidate(request, env);
        appendFileSync(env.GITHUB_OUTPUT, 'artifact_id=' + id + '\nrun_id=' + runId + '\n');
        console.log('Selected artifact', id, 'from run', runId);
    } else if (mode === 'publish' || mode === 'preflight') {
        assert.equal(args.length,1);
        const dir = resolve(args[0]);
        const tag = parse(read(join(dir,record))).tag;
        const facts = verifyBundle(dir,localSource(),env.GITHUB_SHA,tag);
        const recordSha = sha(readFileSync(join(dir,record)));
        if (mode === 'preflight') {
            await preflight(request,facts,dir);
            appendFileSync(env.GITHUB_OUTPUT, 'record_sha=' + recordSha + '\n');
        } else {
            assert.equal(env.AF_PUBLISH,'true');
            assert.equal(recordSha, env.AF_RECORD_SHA, 'Candidate changed after preflight');
            await publish(request, facts, dir);
            appendFileSync(env.GITHUB_OUTPUT,'tag=' + tag + '\n');
        }
        console.log(mode, tag, facts.hash);
    } else {
        assert(mode === 'sync' && args.length === 0 && ['true','false'].includes(env.AF_APPLY));
        const apply = env.AF_APPLY === 'true';
        if (apply) assert(cross, 'Set DALAMUD_REPO_TOKEN with Contents write for the distribution repository');
        await trustedHead(request, env.GITHUB_SHA);
        const facts = await publicFacts(request, env.AF_TAG);
        const result = await sync(distribution(api(dist,apply ? cross : undefined)), facts, apply);
        console.log(result.state, facts.v.tag, facts.commit, facts.hash);
        if (result.commit) console.log('Distribution commit (Cloudflare propagation unverified):', result.commit);
        if (result.source) console.log(result.source);
    }
}
