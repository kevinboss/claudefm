"""The GlyphNet convolutional network that scores the scene characters for every cell of a frame.

Imported by train.py, distill.py and export.py.
"""
import torch.nn as nn


class GlyphNet(nn.Module):
    def __init__(self, n, c=(16, 24, 32, 32)):
        super().__init__()
        a, b, c3, d = c
        self.c1 = nn.Conv2d(3, a, 3, stride=2, padding=1)
        self.c2 = nn.Conv2d(a, b, 3, stride=2, padding=1)
        self.c3 = nn.Conv2d(b, c3, 3, padding=1)
        self.pool = nn.AvgPool2d((2, 1))
        self.c4 = nn.Conv2d(c3, d, 3, padding=1)
        self.head = nn.Conv2d(d, n, 1)
        self.relu = nn.ReLU()

    def forward(self, x):
        """Maps samples (B, 3, H, W) at 8 rows x 4 columns per cell to character scores (B, n, H/8, W/4)."""
        x = self.relu(self.c1(x))
        x = self.relu(self.c2(x))
        x = self.relu(self.c3(x))
        x = self.pool(x)
        x = self.relu(self.c4(x))
        return self.head(x)
