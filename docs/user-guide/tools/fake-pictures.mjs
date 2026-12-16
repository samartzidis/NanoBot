// Made-up pictures for the Picture page screenshots. Each function runs inside the page (screenshots.mjs
// sends its source text), draws on a canvas and returns a Promise of an image File, so no real document
// or photo is ever needed. Use only browser APIs here, nothing from this module's scope.

// A maths worksheet photographed on a table: a slightly turned page on a wooden background.
export function worksheet() {
  const canvas = document.createElement('canvas');
  canvas.width = 1200;
  canvas.height = 1600;
  const g = canvas.getContext('2d');

  // The table
  const wood = g.createLinearGradient(0, 0, canvas.width, canvas.height);
  wood.addColorStop(0, '#8a6a4f');
  wood.addColorStop(1, '#6f533c');
  g.fillStyle = wood;
  g.fillRect(0, 0, canvas.width, canvas.height);

  // The page, turned a little, with a shadow
  g.save();
  g.translate(600, 800);
  g.rotate(-0.025);
  g.shadowColor = 'rgba(0, 0, 0, 0.45)';
  g.shadowBlur = 30;
  g.shadowOffsetX = 8;
  g.shadowOffsetY = 12;
  g.fillStyle = '#fbfaf6';
  g.fillRect(-500, -680, 1000, 1360);
  g.shadowColor = 'transparent';
  g.translate(-500, -680);

  const text = (s, x, y, size, weight = 'normal') => {
    g.font = `${weight} ${size}px Georgia, 'Times New Roman', serif`;
    g.fillStyle = '#222';
    g.fillText(s, x, y);
  };
  text('Maths Practice - Sheet 4', 80, 120, 52, 'bold');
  text('Name: ______________________     Date: ____________', 80, 190, 28);
  g.fillRect(80, 220, 840, 3);

  text('1.  3/4 + 1/8 = ______', 80, 310, 34);
  text('2.  A train leaves at 09:45 and arrives at 11:20.', 80, 400, 34);
  text('     How long is the journey? ______', 80, 450, 34);
  text('3.  Find the area of the triangle.', 80, 540, 34);

  // Question 3's triangle, with its measurements
  g.strokeStyle = '#222';
  g.lineWidth = 4;
  g.beginPath();
  g.moveTo(200, 900);
  g.lineTo(640, 900);
  g.lineTo(340, 620);
  g.closePath();
  g.stroke();
  g.setLineDash([12, 10]);
  g.beginPath();
  g.moveTo(340, 620);
  g.lineTo(340, 900);
  g.stroke();
  g.setLineDash([]);
  g.strokeRect(340, 872, 28, 28);
  text('8 cm', 390, 950, 30);
  text('5 cm', 352, 790, 30);
  text('Area = ______ cm²', 680, 780, 34);

  text('4.  Round 4,736 to the nearest hundred. ______', 80, 1060, 34);
  text('5.  Write 0.35 as a fraction in its simplest form. ______', 80, 1150, 34);
  g.restore();

  return new Promise(resolve =>
    canvas.toBlob(blob => resolve(new File([blob], 'worksheet.jpg', { type: 'image/jpeg' })), 'image/jpeg', 0.9));
}
