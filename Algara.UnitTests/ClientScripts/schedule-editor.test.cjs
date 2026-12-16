const assert = require('node:assert/strict');
const test = require('node:test');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const source = readFileSync(require.resolve('../../Algara.Web/wwwroot/js/schedule-editor.js'), 'utf8');

function editor(isConfirmed = false, inDialog = false) {
    function node(properties) {
        const listeners = {};
        return { ...properties, addEventListener(type, listener) { listeners[type] = listener; },
            fire(type, target = this) { listeners[type]({ target }); },
            dispatch(type, event) { listeners[type](event); } };
    }
    const team = node({ selectedOptions: [{ dataset: { members: '1,2' } }] });
    const confirmed = node({ checked: isConfirmed });
    const agreement = node({ checked: false });
    const fields = node({ hidden: false });
    const people = [{ value: '1', checked: false }, { value: '2', checked: false }, { value: '3', checked: true }];
    const inputs = { '[data-team]': team, '[data-confirmed]': confirmed, '[data-agreement]': agreement, '[data-confirmed-fields]': fields };
    const form = node({ querySelector: key => inputs[key], querySelectorAll: () => people });
    const document = node({ querySelector: () => inDialog ? null : form });
    runInNewContext(source, { document });
    if (inDialog) document.dispatch('admin:editor', { detail: { root: { querySelector: () => form } } });
    return { form, team, confirmed, agreement, fields, people };
}

test('opening or redisplaying a visit preserves the per-visit crew', () => {
    const { people } = editor();
    assert.deepEqual(people.map(person => person.checked), [false, false, true]);
});

test('a visit opened in the shared editor preserves its roster until a team is explicitly chosen', () => {
    const { team, people, fields, confirmed } = editor(false, true);
    assert.deepEqual(people.map(person => person.checked), [false, false, true]);
    assert.equal(fields.hidden, true);
    team.fire('change');
    assert.deepEqual(people.map(person => person.checked), [true, true, false]);
    confirmed.checked = true;
    confirmed.fire('change');
    assert.equal(fields.hidden, false);
});

test('changing teams replaces crew with team defaults including an empty team', () => {
    const { team, people } = editor();
    team.fire('change');
    assert.deepEqual(people.map(person => person.checked), [true, true, false]);
    team.selectedOptions = [{ dataset: {} }];
    team.fire('change');
    assert.ok(people.every(person => !person.checked));
});

test('agreement fields follow final status and changing agreed visit details resets agreement', () => {
    const { form, fields, confirmed, agreement } = editor(true);
    assert.equal(fields.hidden, false);
    agreement.checked = true;
    form.fire('input', agreement);
    form.fire('input', { name: 'Form.OverrideReason' });
    assert.equal(agreement.checked, true);
    form.fire('input', { name: 'Form.ArrivalFrom' });
    assert.equal(agreement.checked, false);
    confirmed.checked = false;
    confirmed.fire('change');
    assert.equal(fields.hidden, true);
});
