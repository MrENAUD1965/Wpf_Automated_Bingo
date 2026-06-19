using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net.NetworkInformation;
using System.Speech.Synthesis;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;

namespace Wpf_Automated_Bingo
{
    // Minimal Board75 implementation to satisfy MainWindow usage.
    // Adjust visuals/behavior to match your real board UI when available.
    public class Board75
    {
        readonly Panel _host;
        readonly HashSet<int> _marked = new();

        public Board75(Panel host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
        }

        public void ClearMarks()
        {
            _marked.Clear();
            // Clear simple visual markings if the host contains Buttons for numbers.
            foreach (UIElement child in _host.Children)
            {
                if (child is Button btn)
                {
                    btn.ClearValue(Button.BackgroundProperty);
                    btn.ClearValue(Button.BorderBrushProperty);
                }
            }
        }

        public void MarkNumber(int number)
        {
            if (!_marked.Add(number)) return;

            // Try to highlight a Button child whose Tag is the number (common pattern).
            foreach (UIElement child in _host.Children)
            {
                if (child is Button btn && btn.Tag is int t && t == number)
                {
                    btn.Background = Brushes.LightBlue;
                    btn.BorderBrush = Brushes.DarkBlue;
                    break;
                }
            }
        }
    }

    // Holds card UI + state for convenient checking
    public class CardState
    {
        public Border BorderRef;
        public Grid GridRef;
        public Button[,] Buttons = new Button[5, 5];
        public bool[,] Marked = new bool[5, 5];

        public bool AlreadyWon; // avoid repeat announcements
        public int CardNumber; // store card number for identification
    }

    public partial class MainWindow : Window
    {
        readonly Random _rng = new();
        Board75 _board75;
        readonly HashSet<int> _calledNumbers = new();

        readonly List<CardState> _cards = new();
        DispatcherTimer _autoCallTimer;
        SpeechSynthesizer _synth;
        DispatcherTimer _flashTimer;
        List<Button> _flashButtons = new();
        int _flashToggleCount = 0;
        const int FlashCycles = 30;

        public MainWindow()
        {
            InitializeComponent();

            // wire up simple handlers
            Loaded += MainWindow_Loaded;
            NewCardsButton.Click += NewCardsButton_Click;
            NextButton.Click += NextButton_Click;
            ResetCallerButton.Click += ResetCallerButton_Click;
            VerifyButton.Click += VerifyButton_Click;
            AutoCallCheck.Checked += AutoCallCheck_Checked;
            AutoCallCheck.Unchecked += AutoCallCheck_Unchecked;
            CardCountUpButton.Click += CardCountUpButton_Click;
            CardCountDownButton.Click += CardCountDownButton_Click;
            NumberOfCardsTextBox.PreviewTextInput += NumberOfCardsTextBox_PreviewTextInput;
            NumberOfCardsTextBox.TextChanged += NumberOfCardsTextBox_TextChanged;

            // setup auto call timer
            _autoCallTimer = new DispatcherTimer();
            _autoCallTimer.Tick += (s, e) => NextButton_Click(s, null);
        }

        void MainWindow_Loaded(object? sender, RoutedEventArgs e)
        {
            // populate 75-board host with buttons 1..75
            Board75Host.Children.Clear();
            for (int i = 1; i <= 75; i++)
            {
                var btn = new Button
                {
                    Width =40,
                    Height = 40,
                    Content = i.ToString(),
                    Tag = i,
                    Margin = new Thickness(2),
                    Padding = new Thickness(2),
                   //// MinWidth = 36,
                   /// MinHeight = 24,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Board75Host.Children.Add(btn);
            }

            _board75 = new Board75(Board75Host);

            // initialize TTS
            try
            {
                _synth = new SpeechSynthesizer();
                // populate voice combo
                VoiceCombo.Items.Clear();
                foreach (var v in _synth.GetInstalledVoices().Select(v => v.VoiceInfo.Name))
                    VoiceCombo.Items.Add(v);
                if (VoiceCombo.Items.Count > 0) VoiceCombo.SelectedIndex = 0;
                VoiceCombo.SelectionChanged += VoiceCombo_SelectionChanged;
            }
            catch
            {
                // if Speech isn't available, disable TTS controls
                TtsCheck.IsEnabled = false;
                VoiceCombo.IsEnabled = false;
            }

            // create initial cards (read from NumberOfCardsTextBox, default to 1)
            if (int.TryParse(NumberOfCardsTextBox.Text, out int initialCards))
            {
                CreateCards(Math.Max(1, Math.Min(20, initialCards)));
            }
            else
            {
                CreateCards(1);
            }
        }

        void NewCardsButton_Click(object? sender, RoutedEventArgs e)
        {
            // Read the number of cards from the text box
            if (int.TryParse(NumberOfCardsTextBox.Text, out int cardCount))
            {
                // Ensure the count is within valid range
                cardCount = Math.Max(1, Math.Min(20, cardCount));
                CreateCards(cardCount);
            }
            else
            {
                // Default to 4 cards if parsing fails
                CreateCards(4);
            }
        }

        void ResetCallerButton_Click(object? sender, RoutedEventArgs e)
        {
            StopFlashing();
            _calledNumbers.Clear();
            CalledNumbersListBox.Items.Clear();
            LastCalledText.Text = string.Empty;
            StatusText.Text = string.Empty;
            _board75.ClearMarks();

            // reset cards
            foreach (var c in _cards)
            {
                c.AlreadyWon = false;
                for (int r = 0; r < 5; r++)
                for (int cc = 0; cc < 5; cc++)
                {
                    c.Marked[r, cc] = false;
                    var btn = c.Buttons[r, cc];
                    if (btn != null)
                    {       btn.Width= 50;
                            btn.Height = 50;
                            btn.Background = (r==2 && cc==2) ? Brushes.LightGray : Brushes.White;
                            btn.BorderBrush = Brushes.LightGray;
                    }
                }
                // free center marked
                c.Marked[2, 2] = true;
            }
        }

        void  NextButton_Click(object? sender, RoutedEventArgs e)
        {
            // pick a random non-called number
            var remaining = Enumerable.Range(1, 75).Where(n => !_calledNumbers.Contains(n)).ToList();
            if (remaining.Count == 0)
            {
                StatusText.Text = "All numbers called";
                return;
            }

            int picked = remaining[_rng.Next(remaining.Count)];
            if(AutoCallCheck.IsChecked == true)
            {
                _synth.Rate=SpeedSlider.Value > 1.5 ? 2 : (SpeedSlider.Value < 0.75 ? -2 : 0);
                _synth.SpeakAsync("Number called: " + picked.ToString());

            }
            if(remaining.Count == 1)
            {
              
                _synth.SpeakAsync("All numbers called ..Game over!");
            }
        
            _calledNumbers.Add(picked);
            CalledNumbersListBox.Items.Add(picked);
            LastCalledText.Text = picked.ToString();
            _board75.MarkNumber(picked);

            // mark numbers on all card visuals (each cell's Tag is int number)
            foreach (var card in _cards)
            {
                for (int r = 0; r < 5; r++)
                for (int c = 0; c < 5; c++)
                {
                    var btn = card.Buttons[r, c];
                    if (btn == null) continue;
                    if (btn.Tag is int val && val == picked)
                    {
                        card.Marked[r, c] = true;
                        btn.Background = Brushes.LightBlue;
                        btn.BorderBrush = Brushes.DarkBlue;
                    }
                }
            }

            // check winners
            foreach (var card in _cards)
            {
                if (card.AlreadyWon) continue;
                var wins = GetWinningPatterns(card);
                if (wins.Count > 0)
                {
                    card.AlreadyWon = true;
                    // combine winning buttons (first match)
                    var first = wins.First();
                    StartFlashing(first.Buttons);
                    var message = $"Card {card.CardNumber} wins: {first.Name}";
                    StatusText.Text = message;
                    VerifyButton.IsEnabled = true;

                    if (TtsCheck.IsChecked == true && _synth != null)
                    {                                                                       
                        try
                        {

                            string announce = $"Card number {card.CardNumber} wins with {first.Name}!";
                            _synth.SpeakAsync(announce);
                            CalledNumbersListBox.Items.Add(announce);
                        }
                        catch { /* ignore tts errors */ }
                    }
                }
            }

            // if auto-call enabled, advance timer interval
            if (AutoCallCheck.IsChecked == true)
            {
                _autoCallTimer.Interval = TimeSpan.FromSeconds(SpeedSlider.Value);
                if (!_autoCallTimer.IsEnabled) _autoCallTimer.Start();
            }
        }

        void CreateCards(int count)
        {
            StopFlashing();

            CardHost.Children.Clear();
            _cards.Clear();

            for (int i = 0; i < count; i++)
            {
                var card = CreateSingleCard(i + 1);
                CardHost.Children.Add(card.BorderRef);
                _cards.Add(card);
            }
        }

        CardState CreateSingleCard(int cardNumber)
        {
            int Count=0;
            // Create a container for the card label and the card itself
            var cardContainer = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = new Thickness(2)
            };

            // Add card label (e.g., "Card 1", "Card 2")
            var cardLabel = new TextBlock
            {
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Text = $"Card {cardNumber}",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 4),
                Foreground = Brushes.DarkBlue
            };
            cardContainer.Children.Add(cardLabel);

            // Create a bordered card 5x5 grid
            var border = new Border
            {
                Tag =Count,
                Name ="Card"  + Count++,
                Width = 420,
                Height = 420,
                Margin = new Thickness(2),
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.White
            };

            var grid = new Grid { Margin = new Thickness(2) };

            for (int r = 0; r < 6; r++) grid.RowDefinitions.Add(new RowDefinition()); // 6 rows: 1 header + 5 number rows
            for (int c = 0; c < 5; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());

            // Generate numbers per B/I/N/G/O rules
            var columnsRanges = new []
            {
                Enumerable.Range(1,15).ToList(),
                Enumerable.Range(16,15).ToList(),
                Enumerable.Range(31,15).ToList(),
                Enumerable.Range(46,15).ToList(),
                Enumerable.Range(61,15).ToList(),
            };

            // pick 5 numbers per column (N column will have center free)
            var values = new int[5,5];
            for (int col = 0; col < 5; col++)
            {
                var pool = new List<int>(columnsRanges[col]);
                for (int row = 0; row < 5; row++)
                {
                    if (col == 2 && row == 2)
                    {
                        values[row, col] = 0; // FREE
                        continue;
                    }

                    int idx = _rng.Next(pool.Count);
                    values[row, col] = pool[idx];
                    pool.RemoveAt(idx);
                }
            }


            // Create cardState FIRST before using it
            var cardState = new CardState
            {
                BorderRef = border,
                GridRef = grid,
                CardNumber = cardNumber
            };

         var myBorder1 = new Border();
           myBorder1.BorderBrush = Brushes.SlateBlue;
           myBorder1.BorderThickness = new Thickness(5, 10, 15, 20);
           myBorder1.Background = Brushes.AliceBlue;
           myBorder1.Padding = new Thickness(5);
           myBorder1.CornerRadius = new CornerRadius(15);

           // Add letter headers (B, I, N, G, O)
           var letters = new[] { "B", "I", "N", "G", "O" };
           for (int x = 0; x < 5; x++)
           {
               var conta = new Grid(); 
               conta.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) }); // letter
               TextBlock head = new TextBlock
               {
                   Text = letters[x].ToString(),
                   FontWeight = FontWeights.Bold,
                   FontSize = 14,
                   HorizontalAlignment = HorizontalAlignment.Center,
                   VerticalAlignment = VerticalAlignment.Center,
                   Margin = new Thickness(2)
               };
               conta.Children.Add(head);
               grid.Children.Add(conta);
               Grid.SetRow(conta, 0);
               Grid.SetColumn(conta, x);
           }

           for (int row = 0; row < 5; row++)
           {


               for (int col = 0; col < 5; col++)
               {
                   // container for number (centered)
                   var container = new Grid();
                   container.RowDefinitions.Add(new RowDefinition()); // number

                   // Number button (clickable to toggle mark)
                   Button numBtn;
                   if (col == 2 && row == 2)
                   {
                       numBtn = new Button
                       {


                           Content = "FREE",
                           Tag = 0,
                           Width = 50,
                           Height = 50,
                           Background = Brushes.LightGray,
                           BorderBrush = Brushes.DarkGray,
                           Margin = new Thickness(2),
                           IsEnabled = false
                       };
                       cardState.Marked[row, col] = true;
                   }
                   else
                   {
                       numBtn = new Button
                       {
                           Content = values[row, col].ToString(),
                           Tag = values[row, col],
                           Width = 50,
                           Height = 50,
                           Margin = new Thickness(2),
                           Padding = new Thickness(2),
                           Background = Brushes.White,
                           BorderBrush = Brushes.LightGray
                       };

                       numBtn.Click += CardNumberButton_Click;
                   }

                   // Apply rounded corners using border template
                   ApplyRoundedCornerStyle(numBtn);

                   cardState.Buttons[row, col] = numBtn;

                   Grid.SetRow(numBtn, 0);
                   container.Children.Add(numBtn);

                   Grid.SetRow(container, row + 1);
                   Grid.SetColumn(container, col);
                   grid.Children.Add(container);
               }



           }

            border.Child = grid;
            cardContainer.Children.Add(border);

            cardState.BorderRef = new Border { Child = cardContainer };

            return cardState;
        }

        void CardNumberButton_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is Button b)
            {
                // toggle mark and update underlying state
                foreach (var card in _cards)
                {
                    for (int r = 0; r < 5; r++)
                    for (int c = 0; c < 5; c++)
                    {
                        if (card.Buttons[r, c] == b)
                        {
                            // toggle
                            if (b.Background == Brushes.LightGreen || b.Background == Brushes.LightBlue)
                            {
                                b.Background = Brushes.White;
                                b.BorderBrush = Brushes.LightGray;
                                card.Marked[r, c] = false;
                            }
                            else
                            {
                                b.Background = Brushes.LightGreen;
                                b.BorderBrush = Brushes.DarkGreen;
                                card.Marked[r, c] = true;
                            }
                            return;
                        }
                    }
                }
            }
        }

        void VerifyButton_Click(object? sender, RoutedEventArgs e)
        {
            StopFlashing();
               
            foreach (var card in _cards)
            {
                var wins = GetWinningPatterns(card);
                if (wins.Count > 0)
                {
                   
                    var first = wins.First();
                    StartFlashing(first.Buttons);
                    StatusText.Text = $"Verified: {first.Name}";
                    if (TtsCheck.IsChecked == true && _synth != null)
                    {
                        try
                        {
                            _synth.SpeakAsync($"Verified {first.Name} on card.");

                        }
                        
                        catch { }
                    }
                    return;
                }
            }

            StatusText.Text = "No winning pattern found";
            if (TtsCheck.IsChecked == true && _synth != null)
            {
                try { _synth.SpeakAsync("No winning pattern found"); } catch { }
            }
        }

        // Returns descriptive patterns (Name + Buttons making the pattern)
        List<(string Name, List<Button> Buttons)> GetWinningPatterns(CardState card)
        {
            var results = new List<(string, List<Button>)>();

            bool IsMarked(int r, int c) => card.Marked[r, c];

            // rows
            for (int r = 0; r < 5; r++)
            {
                bool ok = true;
                var parts = new List<Button>();
                for (int c = 0; c < 5; c++)
                {
                    if (!IsMarked(r, c)) { ok = false; break; }
                    parts.Add(card.Buttons[r, c]);
                }
                if (ok) results.Add(($"Row {r + 1}", parts));
            }

            // columns
            for (int c = 0; c < 5; c++)
            {
                bool ok = true;
                var parts = new List<Button>();
                for (int r = 0; r < 5; r++)
                {
                    if (!IsMarked(r, c)) { ok = false; break; }
                    parts.Add(card.Buttons[r, c]);
                }
                if (ok) results.Add(($"Column {c + 1}", parts));
            }

            // diag TL-BR
            {
                bool ok = true;
                var parts = new List<Button>();
                for (int i = 0; i < 5; i++)
                {
                    if (!IsMarked(i, i)) { ok = false; break; }
                    parts.Add(card.Buttons[i, i]);
                }
                if (ok) results.Add(("Diagonal TL-BR", parts));
            }

            // diag TR-BL
            {
                bool ok = true;
                var parts = new List<Button>();
                for (int i = 0; i < 5; i++)
                {
                    if (!IsMarked(i, 4 - i)) { ok = false; break; }
                    parts.Add(card.Buttons[i, 4 - i]);
                }
                if (ok) results.Add(("Diagonal TR-BL", parts));
            }

            // four corners
            {
                var coords = new[] { (0, 0), (0, 4), (4, 0), (4, 4) };
                bool ok = coords.All(t => IsMarked(t.Item1, t.Item2));
                if (ok) results.Add(("Four Corners", coords.Select(t => card.Buttons[t.Item1, t.Item2]).ToList()));
            }

            // full house (blackout)
            {
                bool ok = true;
                var parts = new List<Button>();
                for (int r = 0; r < 5; r++)
                for (int c = 0; c < 5; c++)
                {
                    if (!IsMarked(r, c)) { ok = false; break; }
                    parts.Add(card.Buttons[r, c]);
                }
                if (ok) results.Add(("Full House", parts));
            }

            return results;
        }

        void StartFlashing(List<Button> buttons)
        {
            StopFlashing();
            _flashButtons = buttons.Where(b => b != null).ToList();
            _flashToggleCount = 0;
            _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _flashTimer.Tick += FlashTimer_Tick;
            _flashTimer.Start();
        }

        void FlashTimer_Tick(object? sender, EventArgs e)
        {
            if (_flashButtons == null || _flashButtons.Count == 0) { StopFlashing(); return; }
            bool on = (_flashToggleCount % 2) == 0;
            foreach (var b in _flashButtons)
            {
                if (b == null) continue;
                b.Background = on ? Brushes.Gold : Brushes.OrangeRed;
            }
            _flashToggleCount++;
            if (_flashToggleCount >= FlashCycles)
            {
                StopFlashing();
            }
        }

        void StopFlashing()
        {
            if (_flashTimer != null)
            {
                _flashTimer.Stop();
                _flashTimer.Tick -= FlashTimer_Tick;
                _flashTimer = null;
            }
            // restore colors for flashing buttons
            if (_flashButtons != null)
            {
                foreach (var b in _flashButtons)
                {
                    if (b == null) continue;
                    // if marked keep blue/green else default
                    if (b.Tag is int t && t == 0)
                    {
                        b.Background = Brushes.LightGray;
                        b.BorderBrush = Brushes.DarkGray;
                    }
                    else
                    {
                        // attempt to detect if button is marked by looking at background hues
                        if (b.Background == Brushes.LightBlue || b.Background == Brushes.DarkBlue || b.Background == Brushes.Gold || b.Background == Brushes.OrangeRed)
                            b.Background = Brushes.LightBlue;
                        else
                            b.Background = Brushes.White;
                    }
                }
            }
            _flashButtons = new List<Button>();
        }

        void AutoCallCheck_Checked(object? sender, RoutedEventArgs e)
        {
            _autoCallTimer.Interval = TimeSpan.FromSeconds(SpeedSlider.Value);
            _autoCallTimer.Start();
        }

        void AutoCallCheck_Unchecked(object? sender, RoutedEventArgs e)
        {
            _autoCallTimer.Stop();
        }

        void  VoiceCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_synth == null) return;
            try
            {
                string ?name = VoiceCombo.SelectedItem as string;
                if (VoiceCombo.SelectedItem is string selectedName)
                {
                    _synth.SelectVoice(selectedName);
                    _synth.SpeakAsync(selectedName.ToString());
                   
                }
            
            }
            catch { /* ignore voice selection failure */ }
        }

        void CardCountUpButton_Click(object? sender, RoutedEventArgs e)
        {
            if (int.TryParse(NumberOfCardsTextBox.Text, out int count) && count < 20)
            {
                count++;
                NumberOfCardsTextBox.Text = count.ToString();
                CreateCards(count);
            }
        }

        void CardCountDownButton_Click(object? sender, RoutedEventArgs e)
        {
            if (int.TryParse(NumberOfCardsTextBox.Text, out int count) && count > 1)
            {
                count--;
                NumberOfCardsTextBox.Text = count.ToString();
                CreateCards(count);
            }
        }

        void NumberOfCardsTextBox_PreviewTextInput(object? sender, TextCompositionEventArgs e)
        {
            // Only allow numeric input
            e.Handled = !int.TryParse(e.Text, out _);
        }

        void NumberOfCardsTextBox_TextChanged(object? sender, TextChangedEventArgs e)
        {
            // When text changes, update the card count
            if (int.TryParse(NumberOfCardsTextBox.Text, out int cardCount))
            {
                // Clamp the value between 1 and 20
                cardCount = Math.Max(1, Math.Min(20, cardCount));
                CreateCards(cardCount);
            }
        }

        void ApplyRoundedCornerStyle(Button button)
        {
            // Create a control template with rounded corners
            var template = new ControlTemplate(typeof(Button));

            // Create a border element with rounded corners
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(12)); // Larger radius of 12

            // Create content presenter
            var contentPresenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            contentPresenterFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            contentPresenterFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);

            borderFactory.AppendChild(contentPresenterFactory);
            template.VisualTree = borderFactory;

            button.Template = template;
        }
    }
}