(() => {
  const canvas = document.createElement('canvas');
  canvas.width = canvas.height = 1;
  const context = canvas.getContext('2d');
  for (const element of [document.documentElement, document.body]) {
    if (!element) continue;
    context.clearRect(0, 0, 1, 1);
    context.fillStyle = getComputedStyle(element).backgroundColor;
    context.fillRect(0, 0, 1, 1);
    const pixel = context.getImageData(0, 0, 1, 1).data;
    if (pixel[3] === 0) continue;
    return [0, 1, 2].map(i => Math.round(pixel[i] * pixel[3] / 255 + 255 - pixel[3]));
  }
  return [255, 255, 255];
})()
