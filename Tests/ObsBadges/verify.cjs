// Exercise the actual embedded OBS renderer without starting Twitch or OBS.
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const assert = require('node:assert/strict');

class Element {
  constructor(tag) { this.tag = tag; this.children = []; this.dataset = {}; this.style = {}; this.events = {}; }
  get firstElementChild() { return this.children[0] ?? null; }
  get nextElementSibling() {
    return this.parent?.children[this.parent.children.indexOf(this) + 1] ?? null;
  }
  append(child) { this.insertBefore(child, null); }
  insertBefore(child, next) {
    child.remove();
    const index = next === null ? this.children.length : this.children.indexOf(next);
    assert.ok(index >= 0, 'Insertion reference must belong to the row');
    this.children.splice(index, 0, child);
    child.parent = this;
  }
  remove() {
    if (this.parent) this.parent.children.splice(this.parent.children.indexOf(this), 1);
    this.parent = null;
  }
  querySelector(tag) { return this.children.find(child => child.tag === tag); }
  addEventListener(type, handler) { this.events[type] = handler; }
  dispatchEvent() {}
}

const chat = new Element('main');
const document = {
  body: { classList: { toggle() {} } },
  createElement: tag => new Element(tag),
  createTextNode: text => Object.assign(new Element('#text'), { textContent: text })
};
const source = readFileSync(require('node:path').join(__dirname, '../../ObsServer.cs'), 'utf8');
const renderer = source.slice(source.indexOf('function renderMessages('), source.indexOf('function renderMedia('));
const context = { chat, document, Event, cssColor: value => value, twitchColor: /^#[0-9a-f]{6}$/i };
runInNewContext(renderer, context);
const messages = ['a', 'b', 'c'].map(displayId => ({
  displayId, name: displayId, text: 'hello', nameColor: '#123456',
  badges: [{ imageUrl: 'channel', title: 'Subscriber', isChannel: true },
    { imageUrl: 'moderator', title: 'Moderator', isChannel: true, isSystem: true },
    { imageUrl: 'staff', title: 'Staff', isChannel: false, isSystem: true },
    { imageUrl: 'global', title: 'Prime', isChannel: false }]
}));
const theme = { name: '#FFFFFF', useTwitchNameColor: true };
const render = () => context.renderMessages(theme, messages);
const ids = () => chat.children.map(row => row.dataset.id);
const badgeCount = row => row.children.filter(child => child.className === 'badge').length;
render();
assert.deepEqual(ids(), ['a', 'b', 'c']);
assert.ok(chat.children.every(row => badgeCount(row) === 0));
theme.showTwitchBadges = true;
render();
assert.deepEqual(ids(), ['a', 'b', 'c']);
assert.ok(chat.children.every(row => badgeCount(row) === 4));
assert.equal(chat.children[0].querySelector('strong').style.color, '#123456');
theme.channelBadgesOnly = true;
render();
assert.deepEqual(ids(), ['a', 'b', 'c']);
assert.ok(chat.children.every(row => badgeCount(row) === 1));
assert.equal(chat.children[0].children[0].title, 'Subscriber');
theme.showSystemBadges = true;
render();
assert.deepEqual(ids(), ['a', 'b', 'c']);
assert.ok(chat.children.every(row => badgeCount(row) === 3));
theme.showSystemBadges = false;
render();
assert.ok(chat.children.every(row => badgeCount(row) === 1));
theme.newestAtTop = true;
theme.channelBadgesOnly = false;
render();
assert.deepEqual(ids(), ['c', 'b', 'a']);
const row = chat.children[0];
row.children[0].events.error();
assert.equal(badgeCount(row), 3, 'Failed images must leave no placeholder');
render();
assert.equal(badgeCount(row), 3, 'Polling must not retry a failed image on every update');
theme.showTwitchBadges = false;
render();
assert.deepEqual(ids(), ['c', 'b', 'a']);
assert.ok(chat.children.every(row => badgeCount(row) === 0));
console.log('Passed OBS badge visibility, channel filtering, live switching, row order, colors, and image failure cases.');
