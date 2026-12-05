export const initialState = () => ({ hp: 100, gold: 0, enemyHp: 30 });
export function hit(state) {
  if (state.enemyHp <= 0) return state;
  const enemyHp = Math.max(0, state.enemyHp - 10);
  return { ...state, enemyHp, gold: state.gold + (enemyHp === 0 ? 12 : 0) };
}
export const hurt = state => ({ ...state, hp: state.hp <= 5 ? 100 : state.hp - 5 });
export const respawn = state => ({ ...state, enemyHp: 30 });
