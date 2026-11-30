import test from 'node:test';
import assert from 'node:assert/strict';
import {missingPrinterName, printerOptions, resolveWidgetSnapshot} from '../plasma/contents/ui/WidgetSelection.mjs';

const activeState = {serial: '22E00A111111', name: 'Workshop', live: true, state: 'printing', headline: '3DBenchy'};
const baseSnapshot = {
    version: 1,
    modelPrefixes: {'01P': 'P1S', '22E': 'P2S'},
    labels: {
        'Offline': 'Offline',
        'Waiting for the printer': 'Waiting for the printer',
        'No connection': 'No connection',
    },
    printers: [{id: '22E00A111111', name: 'Workshop'}],
    widgetPrinters: [
        {id: '', state: activeState},
        {id: '22E00A111111', state: activeState},
    ],
};

test('returns null when disconnected or when widget sharing is disabled', () => {
    assert.equal(resolveWidgetSnapshot({}, ''), null);
    assert.equal(resolveWidgetSnapshot({}, '01P00A222222'), null);
    assert.equal(resolveWidgetSnapshot({...baseSnapshot, widgetPrinters: []}, ''), null);
    assert.equal(resolveWidgetSnapshot({...baseSnapshot, widgetPrinters: []}, '01P00A222222'), null);
});

test('automatic widget follows the default entry and pinned printer matches case-insensitively', () => {
    assert.deepEqual(resolveWidgetSnapshot(baseSnapshot, ''), activeState);
    assert.deepEqual(resolveWidgetSnapshot(baseSnapshot, '22E00A111111'), activeState);
    assert.deepEqual(resolveWidgetSnapshot(baseSnapshot, '22e00a111111'), activeState);
});

test('removed pinned printer shows offline instead of falling back or prompting to enable sharing', () => {
    const state = resolveWidgetSnapshot(baseSnapshot, '01P00A222222');
    assert.ok(state, 'must return an offline snapshot rather than null');
    assert.equal(state.serial, '01P00A222222');
    assert.equal(state.name, 'P1S');
    assert.equal(state.live, false);
    assert.equal(state.link, 'offline');
    assert.equal(state.caption, 'Offline');
    assert.equal(state.headline, 'Offline');
    assert.equal(state.stateLine, 'Waiting for the printer');
    assert.equal(state.detail, 'No connection');
    assert.equal(state.info, 'Waiting for the printer');
    assert.notEqual(state.headline, 'Enable desktop widgets in Bambu Bar');
});

test('removed pinned printer uses localized labels and falls back to serial when model prefix is unknown', () => {
    const localized = {
        ...baseSnapshot,
        labels: {
            'Offline': 'Hors ligne',
            'Waiting for the printer': 'En attente de l’imprimante',
            'No connection': 'Aucune connexion',
        },
        widgetPrinters: [{id: '', state: {name: 'Bambu Bar', link: 'unconfigured', live: false}}],
    };
    const state = resolveWidgetSnapshot(localized, 'ZZZ00A999999');
    assert.equal(state.name, 'ZZZ00A999999');
    assert.equal(state.caption, 'Hors ligne');
    assert.equal(state.headline, 'Hors ligne');
    assert.equal(state.stateLine, 'En attente de l’imprimante');
    assert.equal(state.detail, 'Aucune connexion');
    assert.equal(state.info, 'En attente de l’imprimante');
    assert.equal(missingPrinterName({}, '01P00A222222'), '01P00A222222');
});

test('printer picker keeps a removed printer selected last without duplicating active ones', () => {
    assert.deepEqual(printerOptions(baseSnapshot, '22e00a111111', 'Automatic'), [
        {id: '', name: 'Automatic'},
        {id: '22E00A111111', name: 'Workshop'},
    ]);
    assert.deepEqual(printerOptions(baseSnapshot, '01P00A222222', 'Automatic'), [
        {id: '', name: 'Automatic'},
        {id: '22E00A111111', name: 'Workshop'},
        {id: '01P00A222222', name: 'P1S'},
    ]);
});
