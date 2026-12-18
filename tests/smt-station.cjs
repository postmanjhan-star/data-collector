// Offline contract test. Supply Playwright and its Chromium browser. HTTP is fully stubbed.
const {chromium}=require('playwright');
const fs=require('node:fs'), path=require('node:path'), assert=require('node:assert/strict');

const base=path.resolve(__dirname,'..');
const html=fs.readFileSync(path.join(base,'server-php/mes/smt_station_collector.html'),'utf8');
const address='http://station.example.invalid/mes/SMT/smt_station_collector.html';
async function stub() {
  window.calls=[];window.toasts=[];window.pending=[];
  {
    window.WebSocket=class {constructor(url, protocol){if(!/^smt\.[0-9A-F]{48}$/.test(protocol))throw Error("pairing");window.mock=this;this.readyState=1;}
      emit(obj){this.onmessage({data:JSON.stringify(obj)})}
      close(){this.readyState=3;this.onclose();}
    };
  }
  window.Smt={
    start(){window.SmtPageInit()},getQuery(){return new URLSearchParams(location.search)},el:id=>document.getElementById(id),
    apiGet:async()=>({stations:[{station_key:'st02',station_name:'Test'}]}),
    apiPost:(endpoint,body)=>new Promise((resolve,reject)=>{calls.push({endpoint,body});pending.push({resolve,reject})}),
    getOperator:()=>'TEST',setOperator(){},esc:x=>String(x??''),toast:x=>toasts.push(x),table:()=>'',sideBadge:()=>'',raw:()=>'',monitorData:()=>({}),errText:e=>String(e)
  }
}
(async()=>{
  let browser;
  try{
    browser=await chromium.launch({headless:true, ...(process.env.TEST_CHROME ? {executablePath:process.env.TEST_CHROME}:{})});
    const errors=[], dialogs=[];
    async function open(fake){
      const page=await browser.newPage({serviceWorkers:'block'});
      page.setDefaultTimeout(5500);
      page.on('pageerror',e=>{errors.push(e.message); console.log(e.message)});
      page.on('console',m=>{if(m.type()==='error') console.log(m.text().slice(0,200))});
      page.on('dialog',d=>{dialogs.push(d.message());return d.accept()});
      await page.route('**/*',r=>r.request().url().split('?')[0]===address?r.fulfill({body:html,contentType:'text/html'}):r.fulfill({status:200,body:'',contentType:r.request().resourceType()==='stylesheet'?'text/css':'application/javascript'}));
      await page.addInitScript(stub);
      await page.goto(fake ? address+'#collector=smt.'+'A'.repeat(48) : address);
      return page;
    }
    const unpaired=await open(false);
    assert.match(await unpaired.textContent('#scannerConnHint'),/Data Collector/);
    assert.equal(await unpaired.evaluate(()=>!!window.mock),false);
    await unpaired.close();
    const preview=await open(true);
    await preview.evaluate(()=>{
      mock.emit({type:'ready',mode:'preview',operatorStart:true});
      mock.emit({type:'scan',code:'PREVIEW',time:new Date().toISOString()});
    });
    assert.match(await preview.textContent('#scanDisplay'),/PREVIEW/);
    assert.equal(await preview.isDisabled('#startStation'),true);
    assert.equal(await preview.isDisabled('#operator'),true);
    assert.equal(await preview.evaluate(()=>calls.length),0);
    await preview.close();
    const live=await open(true);
    async function connectLive(port) {
      await live.evaluate(port=>{
        mock.emit({type:'ready',mode:'mes',operatorStart:true,mqttEnvironment:'test'});
        mock.emit({type:'status',any_connected:true,enabled:true,ports:[{port,connected:true,direction:'一般'}]});
        window.scanLive=code=>mock.emit({type:'scan',code,port,time:new Date().toISOString()});
      },port);
      await live.waitForFunction(()=>document.querySelector('#station').options.length===2);
    }
    await live.evaluate(()=>localStorage.setItem('smt_station_collector_lock',JSON.stringify({line:'L3',station:'st02'})));
    await connectLive('COM4');
    assert.match(await live.textContent('#routeInfo'),/MQTT 測試/);
    assert.equal(await live.inputValue('#station'),'');
    assert.equal(await live.isDisabled('#operator'),true);
    await live.selectOption('#line','L2');
    await live.selectOption('#station','st02');
    await live.evaluate(()=>scanLive('PRE-ARM'));
    assert.equal(await live.inputValue('#operator'),'');
    assert.equal(await live.evaluate(()=>document.activeElement.id),'operator');
    await live.keyboard.press('Enter');
    assert.equal(await live.isHidden('#startStation'),true);
    await live.keyboard.type('991');await live.keyboard.press('Enter');
    assert.equal(await live.textContent('#modeText'),'正式過站中');
    assert.equal(await live.isDisabled('#station'),true);
    assert.equal(await live.evaluate(()=>calls.length),0);
    await live.evaluate(()=>scanLive('PCB-1'));
    assert.deepEqual(await live.evaluate(()=>calls[0].body),
      {station:'st02',barcode:'PCB-1',for_line:'L2',operator_id:'991',source:'SCAN_GUN'});
    await live.evaluate(()=>{
      window.visibility=hidden=>{
        Object.defineProperty(document,'hidden',{configurable:true,value:hidden});
        document.dispatchEvent(new Event('visibilitychange'));
      };
      scanLive('WAITING');
      visibility(true);
      scanLive('HIDDEN');
      pending.shift().resolve({status:'success'});
    });
    assert.match(await live.textContent('#stationWarning'),/WAITING/);
    assert.match(await live.textContent('#stationWarning'),/HIDDEN/);
    assert.equal(await live.inputValue('#operator'),'991');
    assert.equal(await live.isDisabled('#station'),true);
    await live.evaluate(()=>{
      visibility(false);
      mock.emit({type:'scan',code:'DELAYED',port:'COM4',time:new Date(Date.now()-500).toISOString()});
    });
    assert.equal(await live.textContent('#modeText'),'正式過站中');
    assert.equal(await live.evaluate(()=>calls.length),1);
    await live.evaluate(()=>scanLive('REOPEN'));
    assert.equal(await live.evaluate(()=>calls.length),2);
    assert.equal(await live.evaluate(()=>calls[1].body.operator_id),'991');
    await live.evaluate(()=>pending.shift().resolve({status:'success'}));
    await live.evaluate(()=>{
      window.dispatchEvent(new Event('blur'));
      scanLive('OTHER-WINDOW');
      window.dispatchEvent(new Event('focus'));
    });
    assert.equal(await live.inputValue('#operator'),'991');
    assert.equal(await live.textContent('#modeText'),'正式過站中');
    assert.match(await live.textContent('#stationWarning'),/OTHER-WINDOW/);
    assert.equal(await live.evaluate(()=>calls.length),2);
    console.log('PASS tab switch keeps lock, skips queued/background scans and resumes once');
    await live.click('#startStation');
    assert.equal(await live.inputValue('#operator'),'');
    await live.goto(address+'#collector=smt.'+'B'.repeat(48));
    await live.reload();
    await connectLive('USB scanner-1');
    assert.equal(await live.inputValue('#line'),'L2');
    assert.equal(await live.inputValue('#station'),'st02');
    assert.equal(await live.inputValue('#operator'),'');
    assert.equal(await live.evaluate(()=>document.activeElement.id),'operator');
    await live.keyboard.type('PCB-USB');await live.keyboard.press('Enter');
    await live.evaluate(()=>scanLive('PCB-USB'));
    await live.waitForTimeout(700);
    assert.equal(await live.inputValue('#operator'),'');
    assert.equal(await live.isHidden('#startStation'),true);
    await live.keyboard.type('992');await live.keyboard.press('Enter');
    await live.waitForFunction(()=>document.querySelector('#modeText').textContent==='正式過站中');
    assert.equal(await live.evaluate(()=>calls.length),0);
    await live.evaluate(()=>scanLive('PCB-2'));
    assert.equal(await live.evaluate(()=>calls[0].body.operator_id),'992');
    await live.evaluate(()=>pending.shift().reject(Error('timeout')));
    await live.waitForFunction(()=>document.querySelector('#stationWarning').textContent.includes('PCB-2'));
    await live.evaluate(()=>scanLive('DO-NOT-PASS'));
    assert.equal(await live.evaluate(()=>calls.length),1);
    assert.equal(await live.inputValue('#operator'),'');
    await live.keyboard.type('993');await live.keyboard.press('Enter');
    await live.evaluate(()=>mock.emit({type:'status',enabled:true,any_connected:false,ports:[]}));
    await live.evaluate(()=>mock.emit({type:'status',enabled:true,any_connected:true,ports:[{port:'USB scanner-1',connected:true}]}));
    await live.waitForTimeout(700);
    assert.equal(await live.inputValue('#operator'),'');
    assert.equal(await live.isHidden('#startStation'),true);
    await live.evaluate(()=>localStorage.setItem('smt_mes_station:'+location.pathname,
      JSON.stringify({line:'L2',station:'removed'})));
    await live.goto(address+'#collector=smt.'+'C'.repeat(48));
    await live.reload();
    await connectLive('COM3');
    assert.equal(await live.inputValue('#station'),'');
    assert.equal(await live.isDisabled('#operator'),true);
    await live.evaluate(()=>scanLive('STATION-REMOVED'));
    assert.equal(await live.evaluate(()=>calls.length),0);
    assert.deepEqual(dialogs,[]);
    await live.close();
    console.log('PASS MES first setup, saved station, fresh operator, USB Enter, pause and failure');
    const staff=await open(true);
    async function desktopLogin(id,autoStart=true,mode='mes') {
      await staff.evaluate(({id,autoStart,mode})=>{
        window.hello=()=>mock.emit({type:'ready',mode,operatorStart:mode==='mes',mqttEnvironment:'test',operator_id:id,autoStart});
        window.statusUpdate=(on=true)=>mock.emit({type:'status',any_connected:on,enabled:true,ports:[{port:'USB scanner-1',connected:on,direction:'一般'}]});
        window.scanStaff=code=>mock.emit({type:'scan',code,port:'USB scanner-1',time:new Date().toISOString()});
        hello();statusUpdate();
      },{id,autoStart,mode});
      await staff.waitForSelector('#station option[value="st02"]',{state:'attached'});
    }
    await desktopLogin('00123');
    assert.equal(await staff.inputValue('#operator'),'00123');
    assert.equal(await staff.isDisabled('#operator'),true);
    assert.equal(await staff.inputValue('#station'),'');
    await staff.evaluate(()=>scanStaff('BEFORE-STATION'));
    assert.equal(await staff.evaluate(()=>calls.length),0);
    await staff.selectOption('#line','L2');
    await staff.selectOption('#station','st02');
    assert.equal(await staff.textContent('#modeText'),'正式過站中');
    assert.equal(await staff.isDisabled('#station'),true);
    assert.equal(await staff.evaluate(()=>JSON.stringify(localStorage).includes('00123')||location.href.includes('00123')),false);
    await staff.evaluate(()=>scanStaff('WITH-ID'));
    assert.equal(await staff.evaluate(()=>calls[0].body.operator_id),'00123');
    await staff.evaluate(()=>pending.shift().reject(Error('timeout')));
    await staff.waitForFunction(()=>document.querySelector('#stationWarning').textContent.includes('WITH-ID'));
    await staff.evaluate(()=>{statusUpdate();scanStaff('AFTER-FAIL');});
    assert.equal(await staff.evaluate(()=>calls.length),1);
    assert.equal(await staff.textContent('#startStation'),'繼續過站');
    await staff.click('#startStation');
    await staff.click('#startStation');
    await staff.keyboard.press('Enter');
    await staff.evaluate(()=>{statusUpdate();scanStaff('AFTER-PAUSE');});
    assert.equal(await staff.evaluate(()=>calls.length),1);
    await staff.goto(address+'#collector=smt.'+'C'.repeat(48));
    await staff.reload();
    await desktopLogin('B456');
    assert.equal(await staff.inputValue('#station'),'st02');
    assert.equal(await staff.textContent('#modeText'),'正式過站中');
    await staff.evaluate(()=>scanStaff('NEXT-SHIFT'));
    assert.equal(await staff.evaluate(()=>calls[0].body.operator_id),'B456');
    await staff.evaluate(()=>pending.shift().resolve({status:'success'}));
    await staff.evaluate(()=>{statusUpdate(false);statusUpdate();scanStaff('AFTER-DROP');});
    assert.equal(await staff.evaluate(()=>calls.length),1);
    await staff.evaluate(()=>mock.close());
    assert.equal(await staff.inputValue('#operator'),'');
    await staff.goto(address+'#collector=smt.'+'D'.repeat(48));
    await staff.reload();
    await desktopLogin('B456',false);
    await staff.evaluate(()=>scanStaff('AFTER-REOPEN'));
    assert.equal(await staff.evaluate(()=>calls.length),0);
    await staff.goto(address+'#collector=smt.'+'E'.repeat(48));
    await staff.reload();
    await desktopLogin('P009',true,'preview');
    await staff.evaluate(()=>scanStaff('TEST-ONLY'));
    assert.equal(await staff.inputValue('#operator'),'P009');
    assert.equal(await staff.evaluate(()=>calls.length),0);
    await staff.close();
    console.log('PASS desktop operator handoff, auto-lock, shift change, pause, failure, reconnect and preview');
    const usb=await open(true);
    await usb.evaluate(()=>{
      mock.emit({type:'ready',mode:'mes'});
      mock.emit({type:'status',any_connected:true,enabled:true,ports:[{port:'USB scanner-1',connected:true,direction:'一般'}]});
    });
    assert.match(await usb.textContent('#comStatus'),/USB scanner-1/);
    await usb.keyboard.type('PRE-ARM');
    assert.equal(await usb.inputValue('#operator'),'TEST');
    await usb.click('#lockBtn');await usb.click('#startStation');
    await usb.keyboard.type('USB-1');await usb.keyboard.press('Enter');
    assert.equal(await usb.textContent('#modeText'),'正式過站中');
    assert.equal(await usb.evaluate(()=>calls.length),0);
    await usb.evaluate(()=>mock.emit({type:'scan',code:'USB-1',port:'USB scanner-1',time:new Date().toISOString()}));
    assert.equal(await usb.evaluate(()=>calls[0].body.barcode),'USB-1');
    await usb.evaluate(()=>{
      pending.shift().resolve({status:'success'});
      mock.emit({type:'status',any_connected:false,enabled:true,ports:[]});
    });
    assert.equal(await usb.isDisabled('#startStation'),true);
    assert.match(await usb.textContent('#stationWarning'),/設備已離線/);
    await usb.close();
    for(const [port,direction] of [['COM4','一般'],['COM3','下掃'],['TCP 127.0.0.1:55256','上掃']]){
      const single=await open(true);
      await single.evaluate(({port,direction})=>{
        mock.emit({type:'ready',mode:'mes'});
        mock.emit({type:'status',any_connected:true,enabled:true,ports:[{port,connected:true,direction}]});
      },{port,direction});
      await single.click('#lockBtn');await single.click('#startStation');
      await single.evaluate(({port,direction})=>mock.emit({type:'scan',code:'ONLY',port,direction,time:new Date().toISOString()}),{port,direction});
      assert.equal(await single.evaluate(()=>calls.length),1);
      assert.ok((await single.textContent('#scanDisplay')).includes(direction+'（'+port+'）'));
      await single.close();
    }
    const page=await open(true);
    assert.equal(await page.evaluate(()=>location.hash),'');
    await page.evaluate(()=>{
      mock.emit({type:'ready',mode:'mes'});
      mock.emit({type:'status',any_connected:true,enabled:true,ports:[{port:'COM3',connected:true,direction:'上掃'}]});
      window.scan=(code,other={})=>mock.emit({type:'scan',code,port:'COM3',direction:'上掃',time:new Date().toISOString(),...other});
      scan('NOT-ARMED');
    });
    await page.click('#startStation');assert.equal(await page.evaluate(()=>calls.length),0);
    await page.click('#lockBtn');await page.click('#startStation');
    await page.evaluate(()=>{scan('PANEL-1');scan('PANEL-2');scan('PANEL-1',{port:'COM4'});scan('NOREAD');scan('DUPE',{duplicate:true})});
    assert.deepEqual(await page.evaluate(()=>calls),[{endpoint:'smt_station_pass.php',body:{station:'st02',barcode:'PANEL-1',for_line:'L1',operator_id:'TEST',source:'SCAN_GUN'}}]);
    await page.evaluate(()=>pending.shift().resolve({status:'success',station:'st02',panel_id:1}));
    await page.waitForFunction(()=>calls.length===2);
    assert.equal(await page.evaluate(()=>calls[1].body.barcode),'PANEL-2');
    await page.evaluate(()=>{scan('PANEL-3');pending.shift().reject(Error('timeout'))});
    await page.waitForFunction(()=>document.querySelector('#stationWarning').textContent.includes('PANEL-3'));
    await page.evaluate(()=>scan('AFTER-ERROR'));
    assert.equal(await page.evaluate(()=>calls.length),2);
    await page.click('#startStation');
    await page.evaluate(()=>{scan('ACK-UNKNOWN');scan('NEXT');mock.close();pending.shift().resolve({status:'success'})});
    assert.equal(await page.evaluate(()=>calls.length),3);
    assert.match(await page.textContent('#stationWarning'),/NEXT/);
    await page.close();
    console.log('PASS mocked browser: single COM/USB/Network, preview, arming, payload, FIFO, duplicate/NO_READ, failure, disconnect');
    assert.deepEqual(errors,[]);
  } finally { if(browser) await browser.close(); }
})().catch(e=>{console.error(e);process.exitCode=1});
