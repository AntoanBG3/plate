const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { tmpdir } = require('node:os');
const { join } = require('node:path');
const { spawnSync } = require('node:child_process');

test('standalone setup keeps credentials on rerun and refuses to replace a lost .env', t => {
    const dir = fs.mkdtempSync(join(tmpdir(), 'plate-setup-'));
    t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
    fs.copyFileSync(join(__dirname, '../../self-host/setup.sh'), join(dir, 'setup.sh'));
    fs.writeFileSync(join(dir, 'plate-image.tar'), '');
    fs.writeFileSync(join(dir, 'docker'), '#!/bin/sh\necho "$@" >>calls\n', { mode: 0o700 });
    const run = () => spawnSync('sh', [join(dir, 'setup.sh')], {
        encoding: 'utf8', env: { ...process.env, PATH: dir + ':' + process.env.PATH },
    });
    const env = join(dir, '.env');
    const first = run();
    assert.equal(first.status, 0, first.stderr);
    assert.equal(fs.statSync(env).mode & 0o077, 0);
    assert.match(fs.readFileSync(env, 'utf8'), /^POSTGRES_PASSWORD=[a-f0-9]{64}$/m);
    assert.equal(fs.readFileSync(join(dir, 'calls'), 'utf8'), 'compose version\nload -i plate-image.tar\ncompose up -d\n');
    fs.appendFileSync(env, '# Custom settings\n');
    const original = fs.readFileSync(env, 'utf8');
    assert.equal(run().status, 0);
    assert.equal(fs.readFileSync(env, 'utf8'), original);
    fs.unlinkSync(env);
    const lost = run();
    assert.notEqual(lost.status, 0);
    assert.match(lost.stderr, /Restore the matching .env/);
    assert.equal(fs.existsSync(env), false);
    fs.rmSync(join(dir, 'state'), { recursive: true });
    fs.unlinkSync(join(dir, 'plate-image.tar'));
    const incomplete = run();
    assert.notEqual(incomplete.status, 0);
    assert.match(incomplete.stderr, /Missing plate-image.tar/);
    assert.equal(fs.existsSync(env) || fs.existsSync(join(dir, 'state')), false, 'nothing is left behind');
});
