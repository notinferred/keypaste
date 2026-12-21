// Drives an installed keypaste desktop app from outside its process through the macOS accessibility API,
// System Events' keystrokes, CGEvent's pointer and screencapture.
//
// One verb per call, as scripts/lib/desktop-drive.sh defines them; prints what it saw and exits 1 when the verb could
// not be done, 2 when this driver does not implement it. DRIVE_WINDOW names the app's window to act in. When a verb
// cannot be done and DRIVE_TREE_DIR names a folder, the window's accessibility tree is written there, with no text
// field's value. Needs Accessibility and Apple Events to System Events for the process that runs osascript, which a
// hosted runner grants.
//
// Usage: osascript -l JavaScript drive-desktop-macos.js <pid> <verb> [args...]
//        osascript -l JavaScript drive-desktop-macos.js <pid> menu <menu> <item>
//        osascript -l JavaScript drive-desktop-macos.js <pid> tree <why>
//        osascript -l JavaScript drive-desktop-macos.js - dialog|press <process-name> [button] [expected dialogs]
// menu, tree, dialog and press are this driver's own, for the apps beside keypaste that the macOS exercises drive and
// for what they see there.
ObjC.import('Foundation');
ObjC.import('CoreFoundation');
ObjC.import('AppKit');
ObjC.import('CoreGraphics');
ObjC.import('ApplicationServices');
ObjC.import('stdlib');

const TITLE = environment('DRIVE_WINDOW') || 'keypaste';
const DEPTH = 80;
const LIMIT = 4000;
const FIELDS = new Set(['AXTextField', 'AXTextArea']);
// Button takes in a tab, an AXRadioButton in Avalonia and in Qt, and a combo box's AXPopUpButton.
const PRESSABLE = /Button|CheckBox|MenuItem|Link|DisclosureTriangle/;
// Avalonia gives a toggle's state as AXValue: a CheckBox is an AXCheckBox, a ToggleButton or ToggleSwitch an AXButton.
const TOGGLES = /CheckBox|Button/;
const NAMES = ['AXTitle', 'AXValue', 'AXDescription'];
const KEYS = { Return: 36, Tab: 48, Escape: 53, Delete: 117, Home: 115, End: 119, Left: 123, Right: 124, Down: 125, Up: 126 };
const MOUSE = { left: { down: 1, up: 2, button: 0 }, right: { down: 3, up: 4, button: 1 } };
const MOUSE_MOVED = 5;
const HID_TAP = 0;
const events = Application('System Events');
const shell = Application.currentApplication();
shell.includeStandardAdditions = true;

class Refused extends Error {}

class Unimplemented extends Error {}

function environment(name) {
  return ObjC.unwrap($.NSProcessInfo.processInfo.environment.objectForKey($(name))) || '';
}

function print(text) {
  $.NSFileHandle.fileHandleWithStandardOutput.writeData($(`${text}\n`).dataUsingEncoding($.NSUTF8StringEncoding));
}

function until(seconds, probe, interval = 0.25) {
  const deadline = Date.now() + seconds * 1000;
  for (;;) {
    const found = probe();
    if (found !== null && found !== undefined) return found;
    if (Date.now() >= deadline) return null;
    delay(interval);
  }
}

function attempt(read, fallback) {
  try {
    return read();
  } catch (error) {
    return fallback;
  }
}

function text(value) {
  return value === null || value === undefined ? '' : String(value);
}

// The API takes its attribute and action names as NSStrings; a JavaScript string is refused as an illegal argument.
const ax = {
  value(element, name) {
    const out = Ref();
    return $.AXUIElementCopyAttributeValue(element, $(name), out) === 0 ? ObjC.castRefToObject(out[0]) : null;
  },
  text(element, name) {
    const value = ax.value(element, name);
    return value ? text(attempt(() => ObjC.unwrap(value.description), '')) : '';
  },
  children(element) {
    const list = ax.value(element, 'AXChildren');
    const out = [];
    for (let i = 0; list && i < list.count; i++) out.push(list.objectAtIndex(i));
    return out;
  },
  settable(element, name) {
    const out = Ref();
    return $.AXUIElementIsAttributeSettable(element, $(name), out) === 0 && Boolean(out[0]);
  },
  set(element, name, value) {
    return $.AXUIElementSetAttributeValue(element, $(name), value);
  },
  press(element) {
    return $.AXUIElementPerformAction(element, $('AXPress'));
  },
  // AXPosition and AXSize are AXValues, read from their description: {value = x:12.0 y:34.0 type = kAXValueCGPointType}.
  frame(element) {
    const position = /x:(-?[\d.]+) y:(-?[\d.]+)/.exec(ax.text(element, 'AXPosition'));
    const size = /w:([\d.]+) h:([\d.]+)/.exec(ax.text(element, 'AXSize'));
    if (!position || !size) return null;
    return { x: Number(position[1]), y: Number(position[2]), width: Number(size[1]), height: Number(size[2]) };
  },
};

// One element of the tree, its attributes read once each and only when asked for.
class Node {
  constructor(element, depth, parent) {
    this.element = element;
    this.depth = depth;
    this.parent = parent;
    this.read = {};
  }

  attribute(name) {
    if (!(name in this.read)) this.read[name] = ax.text(this.element, name);
    return this.read[name];
  }

  get role() { return this.attribute('AXRole'); }

  get identifier() { return this.attribute('AXIdentifier'); }

  get texts() { return NAMES.map(name => this.attribute(name)); }
}

function application(pid) {
  const app = $.AXUIElementCreateApplication(pid);
  $.AXUIElementSetMessagingTimeout(app, 5);
  return app;
}

function windowsOf(pid) {
  return ax.children(application(pid)).filter(w => ax.text(w, 'AXRole') === 'AXWindow');
}

// The main window's title names the place it shows, as "Items - keypaste"; any other window is named exactly.
function titled(name) {
  return name === TITLE || (TITLE === 'keypaste' && String(name).endsWith(' - keypaste'));
}

function window(pid) {
  return windowsOf(pid).find(w => titled(ax.text(w, 'AXTitle'))) || null;
}

// The window, then each menu or flyout the app has open: an untitled window of its own here, where UI Automation lists it under the window.
function windowAndPopups(pid) {
  const frame = window(pid);
  if (!frame) return [];
  return [frame, ...windowsOf(pid).filter(w => !$.CFEqual(w, frame) && ax.text(w, 'AXTitle') === '')];
}

// Visits the window's elements in tree order until stop says so; returns those visited.
function walk(root, stop) {
  const all = [];
  const visit = (element, depth, parent) => {
    if (depth > DEPTH) return false;
    for (const child of ax.children(element)) {
      if (all.length >= LIMIT) return true;
      const node = new Node(child, depth, parent);
      all.push(node);
      if (stop(node, all.length - 1)) return true;
      if (visit(child, depth + 1, all.length - 1)) return true;
    }
    return false;
  };
  visit(root, 0, -1);
  return all;
}

// A locator is a name, or id:<automation id>, either with [n] for the nth match in tree order.
function locate(locator) {
  const counted = /^(.*)\[(\d+)\]$/.exec(locator);
  const name = counted ? counted[1] : locator;
  const index = counted ? Number(counted[2]) : 1;
  if (name.startsWith('id:')) {
    const id = name.slice(3);
    return { index, matches: node => node.identifier === id };
  }
  return { index, matches: node => node.texts.includes(name) };
}

// The nth element the predicate accepts, once one is there; whole reads the rest of the tree too.
function search(pid, predicate, index = 1, whole = false) {
  let seen = 0;
  for (const root of windowAndPopups(pid)) {
    let at = -1;
    const all = walk(root, (node, i) => {
      if (at < 0 && predicate(node) && ++seen === index) at = i;
      return at >= 0 && !whole;
    });
    if (at >= 0) return { node: all[at], all, index: at };
  }
  return null;
}

function find(pid, predicate, seconds, index = 1, whole = false) {
  return until(seconds, () => search(pid, predicate, index, whole));
}

// The element a verb's locator names, among those the predicate accepts.
function located(pid, locator, predicate = () => true, seconds = 30, whole = false) {
  const { matches, index } = locate(locator);
  return find(pid, node => matches(node) && predicate(node), seconds, index, whole);
}

function present(pid, locator) {
  const { matches, index } = locate(locator);
  return search(pid, matches, index);
}

function front(pid) {
  const found = attempt(() => events.processes.whose({ unixId: pid })(), []);
  if (!found.length) throw new Refused(`no process ${pid} in System Events`);
  found[0].frontmost = true;
  delay(0.3);
}

function setText(node, value, what) {
  const status = ax.set(node.element, 'AXValue', $(value));
  if (status !== 0) throw new Refused(`${what} refused its value (${status})`);
  const read = until(5, () => (ax.text(node.element, 'AXValue') === value ? true : null));
  if (!read) throw new Refused(`${what} reads '${ax.text(node.element, 'AXValue')}'`);
  return `set ${what}`;
}

function settableText(node) {
  return FIELDS.has(node.role) || ax.settable(node.element, 'AXValue');
}

function enabled(node, seconds) {
  return until(seconds, () => (ax.text(node.element, 'AXEnabled') === '0' ? null : true)) !== null;
}

function press(node, locator, beforePress) {
  if (!enabled(node, 10)) throw new Refused(`'${locator}' stayed disabled for 10 s`);
  if (beforePress) beforePress();
  // A press answers only once what it starts, such as a save, has run: wait as a person would, not the default 6 s.
  $.AXUIElementSetMessagingTimeout(node.element, 60);
  const began = Date.now();
  const status = ax.press(node.element);
  if (status !== 0) throw new Refused(`'${locator}' refused AXPress (${status}) after ${Date.now() - began} ms`);
}

// A cell's text can sit ten levels below the clickable row. Use the search's depth limit for the hit test too.
function over(pid, node, point, trace, listHit) {
  const out = Ref();
  const status = $.AXUIElementCopyElementAtPosition(application(pid), point.x, point.y, out);
  if (trace) trace.hit = `AX error ${status}`;
  if (status !== 0) return false;
  let hit = ObjC.castRefToObject(out[0]);
  for (let depth = 0; hit && depth <= DEPTH; depth++) {
    if (trace) {
      const role = ax.text(hit, 'AXRole');
      if (!depth) trace.hit = role || 'unknown role';
      if (role === 'AXList') return depth === 0 && !!listHit && listHit(hit, point, trace);
      if (PRESSABLE.test(role)) {
        trace.hit = `inside ${role}`;
        return false;
      }
    }
    if ($.CFEqual(hit, node.element)) return true;
    hit = ax.value(hit, 'AXParent');
  }
  return false;
}

// A real pointer click at the element's centre, once the app has brought it into view.
function click(pid, node, locator, kind, resolve, beforePress) {
  $.AXUIElementPerformAction(node.element, $('AXScrollToVisible'));
  front(pid);
  const trace = resolve ? {} : null;
  // A frame can trail a layout that has just changed, so its centre is clicked only once the screen shows the element there.
  function hitCentre() {
    if (trace) trace.hit = 'no matching frame';
    const target = resolve ? resolve() : { value: node, owner: node };
    if (!target) return null;
    const frame = ax.frame(target.value.element);
    if (!frame || frame.width <= 0 || frame.height <= 0) return null;
    const centre = { x: Math.round(frame.x + frame.width / 2), y: Math.round(frame.y + frame.height / 2) };
    return over(pid, target.owner, centre, trace, target.listHit) ? centre : null;
  }
  const point = until(5, hitCentre);
  if (!point && trace) throw new Refused(`field row did not own the value centre (${trace.hit})`);
  if (!point) throw new Refused(`'${locator}' is not what the screen shows at its centre: ${JSON.stringify(ax.frame(node.element))}`);
  const mouse = MOUSE[kind];
  for (const type of [MOUSE_MOVED, mouse.down, mouse.up]) {
    // Hover can reveal row actions. Check the same point again before pressing.
    if (resolve && type === mouse.down) {
      const current = hitCentre();
      if (!current) throw new Refused(`field hit changed on hover (${trace.hit})`);
      if (current.x !== point.x || current.y !== point.y) throw new Refused('field centre moved on hover');
    }
    if (beforePress && type === mouse.down) {
      beforePress();
      if (!over(pid, node, point)) throw new Refused('the item menu moved before the click');
    }
    $.CGEventPost(HID_TAP, $.CGEventCreateMouseEvent(null, type, point, type === MOUSE_MOVED ? 0 : mouse.button));
    delay(0.08);
  }
  return point;
}

function focused(node) {
  return ax.text(node.element, 'AXFocused') === '1';
}

// Whether the keyboard is in the element or in what it holds, since a form's password field hands it to the editor inside.
function holdsFocus(element, depth = 0) {
  if (ax.text(element, 'AXFocused') === '1') return true;
  return depth < 8 && ax.children(element).some(inner => holdsFocus(inner, depth + 1));
}

// The row handles the click. Its label and masked value share a name, and a refresh can replace both.
function customField(pid, name, editing) {
  const root = window(pid);
  if (!root) return null;
  const tree = walk(root, () => false);
  if (tree.length >= LIMIT || tree.some(node => node.depth >= DEPTH)) {
    throw new Refused('the window exceeded the accessibility tree limits');
  }
  const lists = tree.filter(n => n.identifier === 'CustomFields');
  if (lists.length > 1) throw new Refused('multiple custom field lists in the window');
  const list = lists[0];
  if (!list || list.role !== 'AXList') return null;
  function ancestor(node, id) {
    for (let at = node.parent; at >= 0; at = tree[at].parent) {
      if (tree[at].identifier === id) return tree[at];
      if (tree[at] === list) break;
    }
    return null;
  }
  const all = tree.filter(n => ancestor(n, 'CustomFields') === list);
  function one(id) {
    const matches = all.filter(node => node.identifier === id);
    return matches.length === 1 ? matches[0] : null;
  }
  if (editing) {
    const editor = one('EditedField');
    const label = one('EditedFieldName');
    const value = one('EditedFieldValue');
    if (!editor || !label || !value || ancestor(label, 'EditedField') !== editor || ancestor(value, 'EditedField') !== editor) return null;
    return label.attribute('AXValue') === name && holdsFocus(value.element) ? value : null;
  }
  const cell = one(`CopyField:${name}`);
  const columns = cell && ancestor(cell, 'Columns');
  const surface = columns && ancestor(columns, 'Surface');
  const owner = surface && tree[surface.parent];
  // FieldRow's template has one root, Surface. A group containing multiple rows cannot own this click.
  if (!owner || owner.role !== 'AXGroup' || !ancestor(owner, 'PART_ItemsPresenter')) return null;
  if (all.some(n => n.parent === surface.parent && n !== surface)) return null;
  if (!all.some(n => n.identifier === 'Label' && tree[n.parent] === columns && n.attribute('AXValue') === name)) return null;
  const value = all.find(n => n.identifier === 'FieldValue' && ancestor(n, cell.identifier) === cell);

  // macOS can report the list itself. Only a single path to this row identifies the item at that hit.
  function listHit(hit, point, trace) {
    function miss(reason) { trace.hit = `AXList, ${reason}`; return false; }
    if (!$.CFEqual(hit, list.element)) return miss('different list');
    for (let part = owner; part !== list; part = tree[part.parent]) {
      if (all.some(n => n !== part && n.parent === part.parent)) return miss('additional item branch');
    }
    if (one('Surface') !== surface || one('FieldValue') !== value || !one('Label')) return miss('ambiguous row');
    if (all.filter(n => n.identifier.startsWith('CopyField:')).length !== 1) return miss('ambiguous field');
    // A missing frame or an edge proves neither a hit on a value nor a miss on a button.
    function position(node) {
      const box = ax.frame(node.element);
      if (!box || !(box.width > 0 && box.height > 0)) return null;
      const right = box.x + box.width;
      const bottom = box.y + box.height;
      if (![box.x, box.y, right, bottom].every(Number.isFinite)) return null;
      if (point.x < box.x || point.x > right || point.y < box.y || point.y > bottom) return 'outside';
      if (point.x > box.x && point.x < right && point.y > box.y && point.y < bottom) return 'inside';
      return null;
    }
    if (![list, owner, value].every(node => position(node) === 'inside')) return miss('unverified field geometry');
    return ['CopyButton', 'RevealToggle'].every(id => {
      const button = one(id);
      if (!button || button.role !== 'AXButton' || ancestor(button, cell.identifier) !== cell) return miss(`unverified ${id}`);
      return position(button) === 'outside' || miss(`cannot exclude ${id} at this point`);
    });
  }
  return value ? { value, owner, listHit } : null;
}

// The window's on-screen number: the one of the process's windows whose bounds are the AX window's, at any level,
// since a prompt floats above the others.
function windowNumber(pid) {
  const listed = ObjC.deepUnwrap(ObjC.castRefToObject($.CGWindowListCopyWindowInfo(1 | 16, 0))) || [];
  const every = listed.filter(w => w.kCGWindowOwnerPID === pid);
  const own = every.filter(w => w.kCGWindowLayer === 0);
  if (!every.length) return null;
  const frame = attempt(() => ax.frame(window(pid)), null);
  const same = frame && every.find(w => {
    const b = w.kCGWindowBounds || {};
    return Math.abs(b.X - frame.x) < 2 && Math.abs(b.Y - frame.y) < 2 && Math.abs(b.Width - frame.width) < 2 && Math.abs(b.Height - frame.height) < 2;
  });
  return (same || every.find(w => titled(w.kCGWindowName)) || own[0] || every[0]).kCGWindowNumber;
}

function colours(path) {
  const image = $.NSBitmapImageRep.imageRepWithContentsOfFile($(path));
  if (image.isNil()) throw new Refused(`${path} is not an image`);
  const width = image.pixelsWide;
  const height = image.pixelsHigh;
  const stride = Math.max(1, Math.floor(Math.min(width, height) / 64));
  const seen = new Set();
  for (let y = 0; y < height; y += stride) {
    for (let x = 0; x < width; x += stride) {
      const colour = image.colorAtXY(x, y).colorUsingColorSpace($.NSColorSpace.sRGBColorSpace);
      seen.add([colour.redComponent, colour.greenComponent, colour.blueComponent].map(c => Math.round(c * 255)).join(','));
    }
  }
  return `colours=${seen.size} size=${width}x${height}`;
}

function quoted(value) {
  return `'${value.replace(/'/g, `'\\''`)}'`;
}

function dialogContents(w) {
  return {
    window: text(attempt(() => w.name(), '')),
    texts: attempt(() => w.staticTexts.value(), []).map(text),
    buttons: attempt(() => w.buttons.name(), []).map(text),
  };
}

function dialog(name) {
  const owner = attempt(() => events.processes.byName(name), null);
  if (!owner || !attempt(() => owner.exists(), false)) return [];
  return attempt(() => owner.windows(), []).map(dialogContents);
}

// A line of text that reads KEY=value could carry a value, so the tree keeps only that it was there.
function shown(value) {
  return /[A-Za-z_][A-Za-z0-9_]*=\S/.test(value) ? '<a KEY=value line, not kept>' : JSON.stringify(value);
}

function describe(node, structureOnly) {
  const parts = [`${'  '.repeat(node.depth)}${node.role || '?'}`];
  if (node.identifier) parts.push(`#${structureOnly ? node.identifier.split(':')[0] : node.identifier}`);
  if (structureOnly) return parts.join(' ') + (focused(node) ? ' focused' : '');
  const [title, value, description] = node.texts;
  if (title) parts.push(`title=${shown(title)}`);
  if (value) parts.push(settableText(node) ? `value=<${value.length} characters, not kept>` : `value=${shown(value)}`);
  if (description) parts.push(`description=${shown(description)}`);
  if (focused(node)) parts.push('focused');
  if (ax.text(node.element, 'AXEnabled') === '0') parts.push('disabled');
  return parts.join(' ');
}

// Writes the app's windows and the acted-in window's tree to DRIVE_TREE_DIR; says where, or nothing.
function keepTree(pid, why, structureOnly) {
  const folder = environment('DRIVE_TREE_DIR');
  if (!folder || !(pid > 0)) return '';
  const lines = [structureOnly ? why : `${why}; the app's windows: ${windowsOf(pid).map(w => JSON.stringify(ax.text(w, 'AXTitle'))).join(', ')}`];
  const roots = structureOnly ? windowsOf(pid) : windowAndPopups(pid);
  for (const root of roots) walk(root, node => { lines.push(attempt(() => describe(node, structureOnly), `${'  '.repeat(node.depth)}unread`)); return false; });
  if (!roots.length) lines.push(`no window titled ${JSON.stringify(TITLE)}`);
  const name = `tree-${Date.now()}.txt`;
  $(lines.join('\n') + '\n').writeToFileAtomicallyEncodingError($(`${folder}/${name}`), true, $.NSUTF8StringEncoding, null);
  return `; the window's tree is in ${name}`;
}

function sendKey(pid, chord) {
  front(pid);
  const modified = /^(cmd|ctrl|shift)\+(.+)$/.exec(chord);
  const key = modified ? modified[2] : chord;
  const using = modified && { using: { cmd: 'command down', ctrl: 'control down', shift: 'shift down' }[modified[1]] };
  if (key in KEYS && using) events.keyCode(KEYS[key], using);
  else if (key in KEYS) events.keyCode(KEYS[key]);
  else if (using && key.length === 1 && modified[1] !== 'shift') events.keystroke(key, using);
  else throw new Unimplemented(`the chord ${chord}`);
}

// AXSelected can add a row without changing the item shown in the detail pane.
function itemSelection(pid, listId, name) {
  const root = window(pid);
  if (!root) return null;
  const all = walk(root, () => false);
  if (all.length >= LIMIT || all.some(n => n.depth >= DEPTH)) throw new Refused('incomplete item tree');
  const lists = all.filter(n => n.identifier === listId && n.role === 'AXList');
  if (lists.length !== 1) return null;
  const rows = all.filter(node => {
    if (node.role !== 'AXRow') return false;
    for (let i = node.parent; i >= 0; i = all[i].parent) if (all[i].role === 'AXList') return all[i] === lists[0];
    return false;
  });
  const matches = rows.filter(n => n.attribute('AXTitle').startsWith(name + ', '));
  if (matches.length !== 1) return null;
  const selected = rows.filter(n => n.attribute('AXSelected') === '1');
  const title = all.filter(n => n.identifier === (listId === 'Rows' ? 'EntryTitle' : 'DetailTitle'));
  const ready = selected.length === 1 && selected[0] === matches[0] && title.length === 1 && title[0].attribute('AXValue') === name;
  return { row: matches[0], selected, ready };
}

function requireItem(pid, listId, name) {
  const current = itemSelection(pid, listId, name);
  if (!current || !current.ready) throw new Refused('the requested item is not the sole selection and displayed detail');
}

function act(pid, action, args) {
  switch (action) {
    case 'window': {
      const frame = until(Number(args[0]), () => window(pid));
      if (!frame) throw new Refused(`no window named ${TITLE} for process ${pid} within ${args[0]} s`);
      return `window '${TITLE}' of process ${pid}`;
    }
    case 'windows':
      return windowsOf(pid).map(w => ax.text(w, 'AXTitle')).join('\n');
    case 'screenshot': {
      const number = until(10, () => windowNumber(pid));
      if (number === null) throw new Refused(`no on-screen window of process ${pid}`);
      shell.doShellScript(`/usr/sbin/screencapture -x -o -l ${number} ${quoted(args[0])}`);
      return `${colours(args[0])} window=${number}`;
    }
    case 'type':
      front(pid);
      events.keystroke(args[0]);
      return `typed ${args[0].length} characters`;
    case 'key':
      sendKey(pid, args[0]);
      return `sent ${args[0]}`;
    case 'key-wait': {
      const { matches, index } = locate(args[1]);
      sendKey(pid, args[0]);
      const sent = Date.now();
      let began = sent;
      const found = until(Number(args[2]), () => {
        began = Date.now();
        return search(pid, matches, index);
      }, 0.05);
      if (!found) throw new Refused(`nothing named '${args[1]}' appeared within ${args[2]} s of ${args[0]}`);
      return `found '${args[1]}' ${Date.now() - sent} ms after ${args[0]} (the look that found it began at ${began - sent} ms)`;
    }
    case 'find':
    case 'wait': {
      const found = located(pid, args[0], () => true, action === 'find' ? 30 : Number(args[1]));
      if (!found) throw new Refused(`nothing named '${args[0]}' appeared`);
      return `found '${args[0]}' as ${found.node.role}`;
    }
    case 'wait-gone': {
      const gone = until(Number(args[1]), () => (present(pid, args[0]) ? null : true));
      if (!gone) throw new Refused(`'${args[0]}' was still there after ${args[1]} s`);
      return `gone '${args[0]}'`;
    }
    case 'find-prefix': {
      const found = find(pid, node => node.texts.some(t => t.startsWith(args[0])), 30);
      if (!found) throw new Refused(`nothing starting '${args[0]}' appeared`);
      return found.node.texts.find(t => t.startsWith(args[0]));
    }
    case 'enabled': {
      const found = located(pid, args[0]);
      if (!found) throw new Refused(`nothing named '${args[0]}' to read`);
      return ax.text(found.node.element, 'AXEnabled') === '0' ? 'not enabled' : 'enabled';
    }
    case 'read': {
      const found = located(pid, args[0]);
      if (!found) throw new Refused(`nothing named '${args[0]}' to read`);
      const [title, value, description] = found.node.texts;
      return value || title || description;
    }
    case 'select-item': {
      const read = () => itemSelection(pid, args[1], args[0]);
      const state = until(10, read);
      if (!state) throw new Refused('no unique matching item in the list');
      const set = (node, selected) => {
        const status = ax.set(node.element, 'AXSelected', $.NSNumber.numberWithBool(selected));
        if (status !== 0) throw new Refused(`the item refused selection (${status})`);
      };
      for (const row of state.selected) if (row !== state.row) set(row, false);
      const current = until(5, read);
      if (!current) throw new Refused('the item went away during selection');
      if (!current.selected.includes(current.row)) set(current.row, true);
      if (!until(5, () => { const item = read(); return item && item.ready ? item : null; })) {
        throw new Refused('the sole selected row and the detail pane did not settle on the requested item');
      }
      return 'verified the sole selected item and its detail';
    }
    case 'select': {
      const found = located(pid, args[0]);
      if (!found) throw new Refused(`no text '${args[0]}' to select`);
      for (let at = found.index; at >= 0; at = found.all[at].parent) {
        const item = found.all[at];
        if (ax.settable(item.element, 'AXSelected')) {
          const status = ax.set(item.element, 'AXSelected', $.NSNumber.numberWithBool(true));
          if (status !== 0) throw new Refused(`the ${item.role} holding '${args[0]}' refused the selection (${status})`);
          // Avalonia accepts the selection of a disabled item and does nothing with it; a choice that moves the app on
          // takes its list away.
          const outcome = until(5, () => {
            if (ax.text(item.element, 'AXSelected') === '1') return '';
            return present(pid, args[0]) ? null : ', and it then left the window';
          });
          if (outcome === null) {
            const disabled = ax.text(item.element, 'AXEnabled') === '0' ? ', which is disabled,' : '';
            throw new Refused(`the ${item.role} holding '${args[0]}'${disabled} is not selected after it was chosen`);
          }
          return `selected '${args[0]}' through its ${item.role}${outcome}`;
        }
      }
      throw new Refused(`nothing holding '${args[0]}' can be selected`);
    }
    case 'select-nth': {
      const found = located(pid, args[0]);
      if (!found) throw new Refused(`no list '${args[0]}'`);
      const wanted = Number(args[1]);
      const item = until(10, () => {
        const items = walk(found.node.element, () => false).filter(node => node.role === 'AXRow');
        return items.length >= wanted ? items[wanted - 1] : null;
      });
      if (!item) throw new Refused(`'${args[0]}' holds fewer than ${wanted} items`);
      const status = ax.set(item.element, 'AXSelected', $.NSNumber.numberWithBool(true));
      if (status !== 0) throw new Refused(`item ${wanted} of '${args[0]}' refused the selection (${status})`);
      if (!until(5, () => (ax.text(item.element, 'AXSelected') === '1' ? true : null))) {
        throw new Refused(`item ${wanted} of '${args[0]}' is not selected after it was chosen`);
      }
      return `selected item ${wanted} of '${args[0]}'`;
    }
    case 'invoke-item':
    case 'invoke':
    case 'toggle': {
      // Avalonia lists no actions on macOS, yet performs AXPress.
      const found = located(pid, args[0], node => PRESSABLE.test(node.role));
      if (!found) throw new Refused(`no button '${args[0]}'`);
      const guard = action === 'invoke-item' ? () => requireItem(pid, args[1], args[2]) : null;
      press(found.node, args[0], guard);
      return `${action === 'toggle' ? 'toggled' : 'invoked'} '${args[0]}'`;
    }
    case 'toggle-state':
    case 'check': {
      const read = action === 'toggle-state';
      const want = { on: '1', off: '0' }[args[1]];
      if (!read && !want) throw new Refused(`check takes on or off, not '${args[1]}'`);
      const toggle = node => TOGGLES.test(node.role) && /^[01]$/.test(node.attribute('AXValue'));
      const found = located(pid, args[0], toggle, 30, read && !!args[1]);
      if (!found) throw new Refused(`no check box or switch '${args[0]}'`);
      // Read the switch and its optional note together without pressing it.
      if (read) {
        if (found.node.attribute('AXValue') === '0') return 'off';
        if (!args[1]) return 'on';
        if (found.all.some(locate(args[1]).matches)) return 'on with note';
        if (found.all.length >= LIMIT || found.all.some(node => node.depth >= DEPTH)) {
          throw new Refused(`the accessibility tree was cut short before ruling out '${args[1]}'`);
        }
        return 'on';
      }
      if (found.node.attribute('AXValue') !== want) {
        press(found.node, args[0]);
        if (!until(5, () => (ax.text(found.node.element, 'AXValue') === want ? true : null))) {
          throw new Refused(`'${args[0]}' reads ${ax.text(found.node.element, 'AXValue')} after it was pressed`);
        }
      }
      return `'${args[0]}' is ${args[1]}`;
    }
    case 'edit-field': {
      const resolve = () => customField(pid, args[0], false);
      const row = until(30, resolve);
      if (!row) throw new Refused('no matching custom field row');
      const point = click(pid, row.value, '', 'left', resolve);
      if (!until(5, () => customField(pid, args[0], true))) throw new Refused('the named field editor did not have keyboard focus');
      return `clicked the field at ${point.x},${point.y} and verified its editor has focus`;
    }
    case 'click-item':
    case 'click':
    case 'right-click': {
      const found = located(pid, args[0]);
      if (!found) throw new Refused(`nothing named '${args[0]}' to click`);
      const guard = action === 'click-item' ? () => requireItem(pid, args[1], args[2]) : null;
      const point = click(pid, found.node, args[0], action === 'right-click' ? 'right' : 'left', null, guard);
      return `${action === 'right-click' ? 'right-clicked' : 'clicked'} '${args[0]}' at ${point.x},${point.y}`;
    }
    case 'focus': {
      const found = located(pid, args[0]);
      if (!found) throw new Refused(`nothing named '${args[0]}' to focus`);
      front(pid);
      ax.set(found.node.element, 'AXFocused', $.NSNumber.numberWithBool(true));
      if (until(2, () => (holdsFocus(found.node.element) ? true : null))) return `focused '${args[0]}'`;
      // As a person does when the field does not take the focus it is given.
      const point = click(pid, found.node, args[0], 'left');
      if (until(3, () => (holdsFocus(found.node.element) ? true : null))) return `focused '${args[0]}' by a click at ${point.x},${point.y}`;
      throw new Refused(`'${args[0]}' did not take the focus, given or clicked at ${point.x},${point.y}`);
    }
    case 'set-after': {
      const found = located(pid, args[0], node => node.role === 'AXStaticText', 30, true);
      if (!found) throw new Refused(`no label '${args[0]}'`);
      const field = found.all.slice(found.index + 1).find(node => node.parent === found.node.parent && FIELDS.has(node.role));
      if (!field) throw new Refused(`no field after '${args[0]}'`);
      return setText(field, args[1], `the field after '${args[0]}'`);
    }
    case 'set-named': {
      // An AutoCompleteBox is an AXGroup whose value is its text.
      const found = located(pid, args[0], settableText);
      if (!found) throw new Refused(`no field named '${args[0]}'`);
      return setText(found.node, args[1], `the field named '${args[0]}'`);
    }
    case 'menu': {
      front(pid);
      const process = events.processes.whose({ unixId: pid })()[0];
      const item = process.menuBars[0].menuBarItems.byName(args[0]).menus[0].menuItems.byName(args[1]);
      if (!attempt(() => item.exists(), false)) throw new Refused(`the ${args[0]} menu holds no '${args[1]}'`);
      if (!attempt(() => item.enabled(), false)) throw new Refused(`'${args[1]}' in the ${args[0]} menu is disabled`);
      item.click();
      return `chose '${args[1]}' from the ${args[0]} menu`;
    }
    case 'tree': {
      const kept = keepTree(pid, args[0] || 'asked for');
      if (!kept) throw new Refused('DRIVE_TREE_DIR names no folder for the tree');
      return kept.replace(/^; /, '');
    }
    case 'dialog':
      return JSON.stringify(dialog(args[0]));
    case 'press': {
      if (/trash/i.test(args[1])) throw new Refused(`'${args[1]}' is never pressed`);
      const owner = events.processes.byName(args[0]);
      const windows = attempt(() => owner.windows(), []);
      if (args[2] && (windows.length !== 1 || JSON.stringify(windows.map(dialogContents)) !== args[2])) {
        throw new Refused(`${args[0]}'s dialog changed before '${args[1]}' could be pressed`);
      }
      const button = windows.map(w => attempt(() => w.buttons.byName(args[1]), null))
        .find(b => b && attempt(() => b.exists(), false));
      if (!button) throw new Refused(`${args[0]} shows no button '${args[1]}'`);
      button.click();
      return `pressed '${args[1]}' in ${args[0]}`;
    }
    default:
      throw new Refused(`no verb named ${action}`);
  }
}

function run(argv) {
  if (argv.length < 2) {
    print('usage: drive-desktop-macos.js <pid> <verb> [args...]');
    $.exit(1);
  }
  const pid = Number(argv[0]);
  try {
    print(act(pid, argv[1], argv.slice(2)));
  } catch (error) {
    if (error instanceof Unimplemented) {
      print(`${error.message} not implemented on macos`);
      $.exit(2);
    }
    const structureOnly = argv[1] === 'edit-field' || argv[1].endsWith('-item');
    const said = error instanceof Refused ? error.message : structureOnly ? `could not verify ${argv[1]}` : `${argv[1]} failed: ${error.message}`;
    print(said + attempt(() => keepTree(pid, `after ${argv[1]} could not be done`, structureOnly), ''));
    $.exit(1);
  }
  $.exit(0);
}
