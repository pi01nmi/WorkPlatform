namespace WorkPlatform.FakeZalo;

internal static class ChatPage
{
    public const string Html = """
<!doctype html>
<html lang="vi"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Zalo Bot giả lập – WorkPlatform</title>
<style>
 body{margin:0;font-family:Segoe UI,Roboto,Arial,sans-serif;background:#eef2f6;display:flex;justify-content:center}
 .app{width:min(560px,100%);height:100vh;display:flex;flex-direction:column;background:#fff;box-shadow:0 0 12px #0001}
 header{background:#0068ff;color:#fff;padding:12px 16px;font-weight:600}
 header small{display:block;font-weight:400;opacity:.85}
 #log{flex:1;overflow:auto;padding:12px;display:flex;flex-direction:column;gap:8px;background:#e9edf2}
 .m{max-width:80%;padding:8px 12px;border-radius:10px;white-space:pre-wrap;line-height:1.4;font-size:14px}
 .user{align-self:flex-end;background:#d7e8ff}
 .bot{align-self:flex-start;background:#fff}
 .stranger,.bot\→stranger{align-self:center;background:#fde8e8;font-size:12px}
 .t{display:block;font-size:11px;color:#777;margin-top:4px}
 form{display:flex;gap:8px;padding:10px;border-top:1px solid #ddd}
 input[type=text]{flex:1;padding:10px;border:1px solid #ccc;border-radius:8px;font-size:14px}
 button{background:#0068ff;color:#fff;border:0;border-radius:8px;padding:0 16px;font-weight:600;cursor:pointer}
 .quick{display:flex;gap:6px;flex-wrap:wrap;padding:8px 10px 0}
 .quick button{background:#eef4ff;color:#0068ff;padding:6px 10px;font-weight:500}
 label{font-size:12px;color:#555;padding:0 10px}
</style></head>
<body><div class="app">
<header>WorkPlatform Bot (giả lập)<small>Chỉ để thử trên máy – không gửi tin Zalo thật</small></header>
<div id="log"></div>
<div class="quick">
 <button type="button" data-c="/trogiup">/trogiup</button><button type="button" data-c="/homnay">/homnay</button>
 <button type="button" data-c="/quahan">/quahan</button><button type="button" data-c="/sapden 7">/sapden 7</button>
 <button type="button" data-c="/trangthai">/trangthai</button>
</div>
<form id="f"><input id="t" type="text" placeholder="Nhập tin, vd: /lienket 123456" autocomplete="off"><button>Gửi</button></form>
<label><input type="checkbox" id="s"> Gửi với tư cách người lạ (kiểm tra bot không trả dữ liệu)</label>
</div>
<script>
const log=document.getElementById('log');let n=-1;
async function refresh(){const r=await fetch('/_ui/messages');const items=await r.json();
 if(items.length===n)return;n=items.length;log.innerHTML='';
 for(const m of items){const d=document.createElement('div');d.className='m '+m.from;d.textContent=m.text;
  const t=document.createElement('span');t.className='t';t.textContent=new Date(m.at).toLocaleTimeString('vi-VN')+' · '+m.from;d.appendChild(t);log.appendChild(d);}
 log.scrollTop=log.scrollHeight;}
async function send(text){await fetch('/_ui/send',{method:'POST',headers:{'content-type':'application/json'},
 body:JSON.stringify({text,stranger:document.getElementById('s').checked})});refresh();}
document.getElementById('f').onsubmit=e=>{e.preventDefault();const i=document.getElementById('t');if(i.value.trim()){send(i.value.trim());i.value='';}};
document.querySelectorAll('.quick button').forEach(b=>b.onclick=()=>send(b.dataset.c));
setInterval(refresh,1000);refresh();
</script></body></html>
""";
}
