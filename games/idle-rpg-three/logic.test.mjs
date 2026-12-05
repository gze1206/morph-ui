import { test } from 'node:test';
import { strict as assert } from 'node:assert';
import { initialState, hit, hurt, respawn } from './logic.mjs';
test('세 번 공격하면 적을 처치하고 골드를 한 번 지급한다', () => {
  let s=initialState(); s=hit(hit(hit(s))); assert.deepEqual(s,{hp:100,gold:12,enemyHp:0});
  assert.deepEqual(hit(s),s); assert.equal(respawn(s).enemyHp,30);
});
test('피격과 자동 회복을 적용한다', () => {
  let s=hurt(initialState()); assert.equal(s.hp,95);
  assert.equal(hurt({...s,hp:5}).hp,100);
});
