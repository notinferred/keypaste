console.log('SERVER pid ' + process.pid + ' token ' + process.env.API_TOKEN);
process.on('SIGINT', () => { console.log('SERVER cleaned up'); process.exit(3); });
setInterval(() => {}, 1000);
