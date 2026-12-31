// Only copy the assets needed by the static sample. Never publish a checkout or an app export.
import { copyFileSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../', import.meta.url));
const app = join(root, 'src/Plate.Web');
const out = process.argv[2];
if (!out) throw new Error('Usage: node tools/build-demo.mjs NEW_DIRECTORY');
mkdirSync(out);
const icons = readFileSync(join(app, 'Views/Shared/_Icons.cshtml'), 'utf8');
const sprite = ['today', 'train', 'food', 'progress', 'settings', 'done', 'play', 'plus', 'trash', 'chevron']
    .map(name => {
        const symbol = icons.match(new RegExp('<symbol id="i-' + name + '"[^>]*>.*?</symbol>', 's'))?.[0];
        if (!symbol || symbol.includes('@')) throw new Error('Expected static SVG symbol for ' + name);
        return symbol;
    }).join('\n');
const html = readFileSync(join(root, 'demo/index.html'), 'utf8');
writeFileSync(join(out, 'index.html'), html.replace('<!-- icons -->', sprite));
for (const name of ['demo.css', 'demo.js']) copyFileSync(join(root, 'demo', name), join(out, name));
for (const name of ['tokens.css', 'app.css']) copyFileSync(join(app, 'wwwroot/css', name), join(out, name));
for (const name of ['icon-192.png', 'preview.jpg']) copyFileSync(join(app, 'wwwroot/icons', name), join(out, name));
copyFileSync(join(root, 'LICENSE'), join(out, 'LICENSE'));
writeFileSync(join(out, '.nojekyll'), '');
