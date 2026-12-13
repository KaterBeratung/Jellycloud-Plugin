// SPDX-License-Identifier: GPL-3.0-only
// Host check for a running isolated Jellyfin lab (see README, "Prüfung im Host"). Run from the lab folder: node <repo>/Services/Jellycloud.Plugin/checks/host.cjs
// Push stays disabled during the run; nothing is sent to the relay.
const crypto=require('node:crypto'),assert=require('node:assert/strict'),{DatabaseSync}=require('node:sqlite')
const {call,login}=require(process.cwd()+'/lab.cjs')
const cfg='/Plugins/7af1c395-b439-4982-825c-c2afab792496/Configuration', root='/Jellycloud/v1', base='http://127.0.0.1:8596'
const raw=(path,body,https=true,method='POST')=>fetch(base+path,{method,headers:{'Content-Type':'application/json',...(https?{'X-Forwarded-Proto':'https'}:{})},body:body?JSON.stringify(body):undefined})
const main=async()=>{
 await login()
 const cred=JSON.parse(fs.readFileSync('login.json'))
 const second='MediaBrowser Client="Jellycloud-Lab", Device="Mac", DeviceId="push-lab-2", Version="1.0"'
 const session=await (await fetch(base+'/Users/AuthenticateByName',{method:'POST',headers:{Authorization:second,'Content-Type':'application/json'},body:JSON.stringify({Username:cred.Name,Pw:cred.Password})})).json()
 globalThis.__auth='MediaBrowser Client="Jellycloud-Lab", Device="Mac", DeviceId="push-lab-2", Version="1.0", Token="'+session.AccessToken+'"'
 const options=await call(cfg)
 // Kein Versand in diesem Lauf: Push bleibt aus, es geht nichts an den Push-Dienst.
 await call(cfg,{...options,EnablePush:false,EnableLibrary:false,EnableSeerr:false,EnablePairing:true,EnableDiscovery:true,EnableSettings:false,EnableStatistics:false,EnableArr:false})
 let info=await call(root+'/capabilities')
 assert.equal(info.PluginVersion,'0.6.0.0')
 assert.ok(info.Features.includes('deviceRevocation')&&!info.Features.includes('settingsSync')&&!info.Features.includes('pushRules'))
 assert.deepEqual(info.SettingsSchemas,[])
 const db=new DatabaseSync('run/data/plugins/Jellyfin.Plugin.Jellycloud/installation.db',{readOnly:true})
 assert.equal(db.prepare('PRAGMA user_version').get().user_version,6)
 console.log('Plugin 0.6.0.0 geladen, Schema auf 6 migriert, Installation',info.InstallationId===db.prepare('SELECT id FROM installation').get().id?'unverändert':'GEÄNDERT')
 const key=crypto.generateKeyPairSync('ec',{namedCurve:'prime256v1'}), other=crypto.generateKeyPairSync('ec',{namedCurve:'prime256v1'})
 const sign=(k,data)=>crypto.sign('sha256',Buffer.from(data),{key:k.privateKey,dsaEncoding:'ieee-p1363'}).toString('base64')
 const pair=async k=>{const c=await call(root+'/me/devices/challenge',{PublicKey:k.publicKey.export({format:'der',type:'spki'}).toString('base64')})
  await call(root+'/me/devices/'+c.BindingId,{Signature:sign(k,Buffer.from(c.Message,'base64'))},'PUT');return c.BindingId}
 const a=await pair(key)
 let rows=await call(root+'/me/devices')
 assert.equal(rows.find(r=>r.BindingId===a).PushUntil,0)
 const msg=id=>['Jellycloud.Revoke.v1',info.InstallationId,id].join('\n')
 const path=root+'/devices/'+a+'/revoke'
 assert.equal((await raw(path,{Signature:sign(key,msg(a))},false)).status,404)            // ohne HTTPS
 assert.equal((await raw(path,{Signature:'AAAA'})).status,400)                           // falsche Laenge
 assert.equal((await raw(path,{Signature:sign(other,msg(a))})).status,204)               // fremder Schluessel: gleiche Antwort ...
 assert.ok((await call(root+'/me/devices')).some(r=>r.BindingId===a))                    // ... aber nichts entfernt
 assert.equal((await raw(path,{Signature:sign(key,msg(crypto.randomUUID()))})).status,204)
 assert.ok((await call(root+'/me/devices')).some(r=>r.BindingId===a))
 assert.equal((await raw(path,{Signature:sign(key,msg(a))})).status,204)                 // ohne Sitzung, mit Geraeteschluessel
 assert.ok(!(await call(root+'/me/devices')).some(r=>r.BindingId===a))
 assert.equal((await raw(path,{Signature:sign(key,msg(a))})).status,204)                 // wiederholbar
 assert.equal((await raw(root+'/me/devices',null,true,'GET')).status,401)                // uebrige Wege weiter nur mit Sitzung
 console.log('Widerruf ohne Sitzung: HTTPS-Pflicht, nur eigener Schlüssel, wiederholbar, keine Auskunft über Existenz')
 const b=await pair(other)
 await call(root+'/me/devices/'+b+'/rules',{Mask:33},'PUT')
 assert.equal(db.prepare('SELECT rules FROM devices WHERE binding=?').get(b).rules,33)
 await assert.rejects(call(root+'/me/devices/'+b+'/rules',{Mask:999},'PUT'),/409/)
 await assert.rejects(call(root+'/me/devices/'+crypto.randomUUID()+'/rules',{Mask:1},'PUT'),/409/)
 const health=await call(root+'/admin/health')
 assert.ok(health.Devices>=1&&health.PushDevices===0&&health.Queued===0&&health.SchemaVersion===6&&health.PausedFor===0)
 console.log('Regeln je Gerät und Diagnose für Administratoren:',JSON.stringify(health))
 await assert.rejects(call(root+'/me/settings/1'),/404/)                                 // abgeschaltet
 await call(cfg,{...await call(cfg),EnableSettings:true})
 info=await call(root+'/capabilities')
 assert.ok(info.Features.includes('settingsSync'));assert.deepEqual(info.SettingsSchemas,[1])
 await call(root+'/me/settings/1',null,'DELETE')
 await assert.rejects(call(root+'/me/settings/1'),/404/)
 await assert.rejects(call(root+'/me/settings/1',null,'GET',false),/403/)
 const op=crypto.randomUUID()
 const first=await call(root+'/me/settings/1',{Revision:0,Operation:op,Body:{theme:'amoled',n:1}},'PUT')
 assert.equal(first.Revision,1)
 assert.equal((await call(root+'/me/settings/1',{Revision:0,Operation:op,Body:{theme:'amoled',n:1}},'PUT')).Revision,1)   // verlorene Antwort
 const stale=await rawAuth('/me/settings/1',{Revision:0,Operation:crypto.randomUUID(),Body:{theme:'graphite'}})
 assert.equal(stale.status,409)
 const current=await stale.json()
 assert.equal(current.Revision,1);assert.deepEqual(current.Body,{theme:'amoled',n:1})
 assert.equal((await call(root+'/me/settings/1',{Revision:1,Operation:crypto.randomUUID(),Body:{theme:'graphite'}},'PUT')).Revision,2)
 const read=await call(root+'/me/settings/1')
 assert.equal(read.Revision,2);assert.deepEqual(read.Body,{theme:'graphite'})
 await assert.rejects(call(root+'/me/settings/2',{Revision:0,Operation:crypto.randomUUID(),Body:{}},'PUT'),/400/)
 await assert.rejects(call(root+'/me/settings/1',{Revision:2,Operation:crypto.randomUUID(),Body:[1]},'PUT'),/400/)
 console.log('Einstellungen: Revision, Wiederholung, Konflikt mit aktuellem Stand, Grenzen')
 await call(root+'/me/settings/1',null,'DELETE')
 // Statistik: abgeschaltet nicht lesbar, aber löschbar; mit Option erst nach Zustimmung, Aufbewahrung innerhalb der Obergrenze.
 await assert.rejects(call(root+'/me/statistics'),/404/)
 await call(root+'/me/statistics',null,'DELETE')
 await call(cfg,{...await call(cfg),EnableStatistics:true,StatisticsRetentionDays:60})
 info=await call(root+'/capabilities')
 assert.ok(info.Features.includes('statistics'))
 let stats=await call(root+'/me/statistics')
 assert.deepEqual(stats,{Consent:false,RetentionDays:60,MaxRetentionDays:60,Days:[]})
 await call(root+'/me/statistics/consent',{Granted:true,RetentionDays:365},'PUT')
 stats=await call(root+'/me/statistics')
 assert.ok(stats.Consent&&stats.RetentionDays===60&&stats.Days.length===0)
 await call(root+'/me/statistics/consent',{Granted:true,RetentionDays:14},'PUT')
 assert.equal((await call(root+'/me/statistics')).RetentionDays,14)
 await assert.rejects(call(root+'/me/statistics',null,'GET',false),/403/)
 await call(root+'/me/statistics',null,'DELETE')
 assert.equal((await call(root+'/me/statistics')).Consent,false)
 await call(cfg,{...await call(cfg),EnableStatistics:false})
 console.log('Statistik: abgeschaltet 404, Zustimmung, Aufbewahrung innerhalb der Obergrenze, Löschen')
 // Radarr und Sonarr: abgeschaltet 404, eigener Schlüssel, nur bekannte Ereignisse, Stand nur für Administratoren. Kein Push.
 const arr=(service,body,key,https=true)=>fetch(base+root+'/arr/'+service,{method:'POST',headers:{'Content-Type':'application/json',...(key?{Authorization:key}:{}),...(https?{'X-Forwarded-Proto':'https'}:{})},body:JSON.stringify(body)})
 const grab={eventType:'Grab',movie:{id:1,title:'Probe',tmdbId:603}}
 assert.equal((await arr('radarr',grab,'Bearer x')).status,404)
 await call(cfg,{...await call(cfg),EnableArr:true})
 assert.equal((await arr('radarr',grab,'Bearer x')).status,401)                          // noch kein Schlüssel
 const arrKey=(await call(root+'/admin/arr-key',{})).Authorization
 assert.match(arrKey,/^Bearer [0-9a-f]{64}$/)
 assert.equal((await arr('radarr',grab,'Bearer '+'0'.repeat(64))).status,401)
 assert.equal((await arr('radarr',grab,arrKey,false)).status,404)                        // ohne HTTPS
 assert.equal((await arr('lidarr',grab,arrKey)).status,404)
 assert.equal((await arr('radarr',{eventType:'Test',movie:{tmdbId:1}},arrKey)).status,204)
 assert.equal((await arr('radarr',grab,arrKey)).status,202)
 assert.equal((await arr('sonarr',{eventType:'ManualInteractionRequired',series:{tmdbId:1399,tvdbId:121361}},arrKey)).status,202)
 const seen=await call(root+'/admin/arr')
 assert.ok(seen.some(r=>r.Service==='radarr'&&r.Tmdb===603&&r.State==='grabbed')&&seen.some(r=>r.Service==='sonarr'&&r.State==='attention'))
 assert.equal((await call(root+'/admin/health')).Queued,0)                              // nichts in die Warteschlange
 await call(cfg,{...await call(cfg),EnableArr:false,ArrHash:''})
 console.log('Radarr/Sonarr: abgeschaltet 404, Schlüssel, HTTPS-Pflicht, Ereignisse, Stand für Administratoren, kein Push')
 await call(root+'/me/devices/'+b,null,'DELETE')
 await call(cfg,{...await call(cfg),EnableSettings:false,EnablePairing:options.EnablePairing})
 db.close()
 console.log('Aufgeräumt; Push blieb aus, nichts ging an den Push-Dienst')
}
let token
const rawAuth=async(path,body)=>fetch(base+root+path,{method:'PUT',headers:{Authorization:authHeader(),'Content-Type':'application/json','X-Forwarded-Proto':'https'},body:JSON.stringify(body)})
const fs=require('node:fs')
function authHeader(){return globalThis.__auth}
main().catch(e=>{console.error(e.message.slice(0,300),e.stack?.split('\n').slice(1,3).join(' | '));process.exitCode=1})
