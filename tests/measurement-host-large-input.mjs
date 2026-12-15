// Keep the complete JSON below the host's 8 MiB stdin limit.
export function nearLimit(input,shape,depth=255) {
  const wrap=leaf=>{
    let value=leaf;
    for(let i=0;i<depth-(shape==='empty-objects'?1:0);i++) value=shape==='arrays'?[value]:{k:value};
    return value;
  };
  const empty=shape==='empty-objects';
  const base={...input,extra:wrap(empty?{}:'')};
  if(empty) base.padding='';
  const length=Buffer.byteLength(JSON.stringify(base));
  const padding='x'.repeat(Math.max(0,8_380_000-length));
  if(empty)base.padding=padding;else base.extra=wrap(padding);
  return JSON.stringify(base);
}
